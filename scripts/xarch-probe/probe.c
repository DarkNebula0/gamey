// xarch-probe: does this Mac let us switch threads into hardware TSO, and does it work?
//
// Mach trap 108 `thread_set_x86_64_compat_trap(mode)` (found in the macOS 27.3 kernel, see docs/wine-12-bugs/README.md §7):
// mode 1 sets the calling thread's flag, so the kernel runs it with ACTLR_EL1.EnTSO; mode 0 clears it.
// It needs the entitlement com.apple.developer.cross-architecture-support, so the probe must be signed with it (build.sh).
// Private, undocumented kernel interface: this tool only reports what happens.
//
//   xarch-probe                  report: OS, sysctls, the trap in a child process, then the memory-ordering litmus test
//   xarch-probe --litmus [N]     only the litmus test (N iterations per run, default 40,000,000)
//   xarch-probe --fork           fork() from a flagged thread, with and without switching the flag off around it
//   xarch-probe --trap-test      (internal) call the trap once and exit with its result
#include <errno.h>
#include <pthread.h>
#include <signal.h>
#include <spawn.h>
#include <stdatomic.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/sysctl.h>
#include <sys/wait.h>
#include <unistd.h>

extern char **environ;

// The trap has no libsystem_kernel stub: x16 = -108, svc #0x80, result in x0.
static inline int xarch_set_tso(int mode)
{
    register long x0 __asm__("x0") = mode;
    register long x16 __asm__("x16") = -108;
    __asm__ volatile("svc #0x80" : "+r"(x0) : "r"(x16) : "memory", "cc");
    return (int)x0;
}

static void print_sysctl(const char *name)
{
    char buf[256]; size_t n = sizeof buf; int ival; size_t isz = sizeof ival;
    if (sysctlbyname(name, buf, &n, NULL, 0) == 0 && n > 0 && n != sizeof ival) { printf("  %-34s %s\n", name, buf); return; }
    if (sysctlbyname(name, &ival, &isz, NULL, 0) == 0) { printf("  %-34s %d\n", name, ival); return; }
    printf("  %-34s (not there: %s)\n", name, strerror(errno));
}

// ---------------------------------------------------------------- litmus: message passing
// T0: x = 1; y = 1.   T1: r1 = y; r2 = x.   r1 == 1 && r2 == 0 is forbidden by x86/TSO, allowed by ARM's weak model.
static _Atomic int x_ __attribute__((aligned(256)));   // x and y on different cache lines: reordering shows up far more often
static _Atomic int y_ __attribute__((aligned(256)));
static _Atomic int go_, done_;
static int stop_;
static long iterations_;
static long weak_;
static bool tso_on_;

static void *writer(void *arg)
{
    (void)arg;
    if (tso_on_ && xarch_set_tso(1) != 0) { fprintf(stderr, "writer: trap failed\n"); abort(); }
    for (long i = 1; i <= iterations_; i++) {
        while (atomic_load_explicit(&go_, memory_order_acquire) != i) { if (stop_) return NULL; }
        atomic_store_explicit(&x_, 1, memory_order_relaxed);
        atomic_store_explicit(&y_, 1, memory_order_relaxed);
        atomic_store_explicit(&done_, 1, memory_order_release);   // tells the coordinator the writer's part is over
    }
    return NULL;
}

static int r1_, r2_;
static _Atomic int reader_go_, reader_done_;
static void *reader(void *arg)
{
    (void)arg;
    if (tso_on_ && xarch_set_tso(1) != 0) { fprintf(stderr, "reader: trap failed\n"); abort(); }
    for (long i = 1; i <= iterations_; i++) {
        while (atomic_load_explicit(&reader_go_, memory_order_acquire) != i) { if (stop_) return NULL; }
        int a = atomic_load_explicit(&y_, memory_order_relaxed);
        int b = atomic_load_explicit(&x_, memory_order_relaxed);
        r1_ = a; r2_ = b;
        atomic_store_explicit(&reader_done_, 1, memory_order_release);
    }
    return NULL;
}

static long run_litmus(bool tso, long iterations)
{
    tso_on_ = tso; iterations_ = iterations; weak_ = 0; stop_ = 0;
    atomic_store(&go_, 0); atomic_store(&reader_go_, 0); atomic_store(&done_, 0); atomic_store(&reader_done_, 0);
    pthread_t w, r;
    pthread_create(&w, NULL, writer, NULL);
    pthread_create(&r, NULL, reader, NULL);
    for (long i = 1; i <= iterations; i++) {
        atomic_store_explicit(&x_, 0, memory_order_relaxed); atomic_store_explicit(&y_, 0, memory_order_relaxed);
        atomic_store_explicit(&done_, 0, memory_order_relaxed); atomic_store_explicit(&reader_done_, 0, memory_order_relaxed);
        atomic_thread_fence(memory_order_seq_cst);
        // release both threads at about the same moment
        atomic_store_explicit(&go_, (int)i, memory_order_release);
        atomic_store_explicit(&reader_go_, (int)i, memory_order_release);
        while (!atomic_load_explicit(&done_, memory_order_acquire) || !atomic_load_explicit(&reader_done_, memory_order_acquire)) { }
        if (r1_ == 1 && r2_ == 0) weak_++;
    }
    stop_ = 1;
    pthread_join(w, NULL); pthread_join(r, NULL);
    return weak_;
}

// A flagged thread starts the two litmus threads without flagging them: do they inherit hardware TSO?
static long inherit_result_;
static void *creator(void *iterations)
{
    if (xarch_set_tso(1) != 0) { fprintf(stderr, "creator: trap failed\n"); abort(); }
    inherit_result_ = run_litmus(false, (long)iterations);
    return NULL;
}

static int litmus_main(long iterations)
{
    printf("memory-ordering litmus (message passing), %ld iterations per run\n", iterations);
    long off1 = run_litmus(false, iterations);
    printf("  thread flag off : r1=1,r2=0 seen %ld times  (ARM may reorder: > 0 expected)\n", off1);
    long on1 = run_litmus(true, iterations);
    printf("  thread flag on  : r1=1,r2=0 seen %ld times  (hardware TSO: must be 0)\n", on1);
    long off2 = run_litmus(false, iterations);
    printf("  thread flag off : r1=1,r2=0 seen %ld times  (control)\n", off2);
    pthread_t c; pthread_create(&c, NULL, creator, (void *)iterations); pthread_join(c, NULL);
    printf("  children of a flagged thread, not flagged themselves: r1=1,r2=0 seen %ld times  (0 = flag inherited, > 0 = NOT inherited)\n", inherit_result_);
    if (on1 == 0 && (off1 > 0 || off2 > 0)) { printf("RESULT: the flag changes memory ordering: hardware TSO is on for flagged threads.\n"); return 0; }
    if (off1 == 0 && off2 == 0) { printf("RESULT: no reordering seen even without the flag, the test is inconclusive (try more iterations).\n"); return 2; }
    printf("RESULT: flagged threads still reordered: the flag did not give TSO.\n");
    return 1;
}

// ---------------------------------------------------------------- the trap, in a child so a kernel without it can't kill the report
static int trap_test_main(void)
{
    int r = xarch_set_tso(1);
    printf("%d\n", r);
    fflush(stdout);
    return r == 0 ? 0 : 3;
}

// ---------------------------------------------------------------- fork() from a thread with the flag (Wine forks to start explorer.exe)
static int fork_variant_;   // 0: plain; 1: flag off around the fork (pthread_atfork style); 2: the child sets the flag on its own thread
static int fork_result_;
static void *fork_thread(void *arg)
{
    (void)arg;
    if (xarch_set_tso(1) != 0) { fork_result_ = -1; return NULL; }
    void *busy = malloc(1 << 20); (void)busy;          // some heap state, like a real process
    if (fork_variant_ == 1) xarch_set_tso(0);
    pid_t pid = fork();
    if (pid == 0) {                                     // child: only what Wine's child does before exec: allocate memory
        if (fork_variant_ == 2) xarch_set_tso(1);
        for (int i = 0; i < 100; i++) { void *p = malloc(64 + i); if (!p) _exit(9); }
        _exit(0);
    }
    if (fork_variant_ == 1) xarch_set_tso(1);
    int st = 0; waitpid(pid, &st, 0);
    fork_result_ = WIFSIGNALED(st) ? 1000 + WTERMSIG(st) : WEXITSTATUS(st);
    return NULL;
}

static int fork_main(void)
{
    const char *names[] = { "flagged thread forks (what Wine does)", "flag off around the fork", "child flags its own thread, then mallocs" };
    int bad = 0;
    for (int v = 0; v < 3; v++) {
        fork_variant_ = v; fork_result_ = -2;
        pthread_t t; pthread_create(&t, NULL, fork_thread, NULL); pthread_join(t, NULL);
        printf("  %-40s child result: %d%s\n", names[v], fork_result_, fork_result_ == 0 ? " (fine)" : fork_result_ >= 1000 ? " (child killed by a signal)" : " (problem)");
        if (fork_result_ != 0) bad++;
    }
    return bad ? 1 : 0;
}

static int run_child_trap(const char *self)
{
    char *argv[] = { (char *)self, "--trap-test", NULL };
    int fds[2]; if (pipe(fds)) return -1;
    posix_spawn_file_actions_t fa; posix_spawn_file_actions_init(&fa);
    posix_spawn_file_actions_adddup2(&fa, fds[1], 1); posix_spawn_file_actions_addclose(&fa, fds[0]);
    pid_t pid;
    int e = posix_spawn(&pid, self, &fa, NULL, argv, environ);
    close(fds[1]);
    if (e) { printf("  could not start the child: %s\n", strerror(e)); return -1; }
    char buf[64] = {0}; ssize_t n = read(fds[0], buf, sizeof buf - 1); (void)n; close(fds[0]);
    int st = 0; waitpid(pid, &st, 0);
    if (WIFSIGNALED(st)) { printf("  trap 108 in a fresh process: the process was killed by signal %d (%s)\n", WTERMSIG(st), strsignal(WTERMSIG(st))); return -2; }
    int r = atoi(buf);
    const char *meaning = r == 0 ? "KERN_SUCCESS: the thread is now flagged" : r == 5 ? "KERN_FAILURE: this process has no cross-architecture entitlement flag (signing?)"
                        : r == 4 ? "KERN_INVALID_ARGUMENT" : "unexpected";
    printf("  trap 108, mode 1, in a fresh process: result %d (%s)\n", r, meaning);
    return r;
}

int main(int argc, char **argv)
{
    if (argc > 1 && !strcmp(argv[1], "--trap-test")) return trap_test_main();
    if (argc > 1 && !strcmp(argv[1], "--fork")) { printf("fork() from a thread with the TSO flag:\n"); return fork_main(); }
    if (argc > 1 && !strcmp(argv[1], "--litmus")) return litmus_main(argc > 2 ? atol(argv[2]) : 40000000L);

    printf("xarch-probe\n");
    print_sysctl("kern.osproductversion"); print_sysctl("kern.osversion"); print_sysctl("kern.version");
    print_sysctl("kern.cross_arch_supported"); print_sysctl("sysctl.proc_translated"); print_sysctl("hw.optional.x86_64");
    print_sysctl("hw.perflevel0.logicalcpu"); print_sysctl("machdep.cpu.brand_string");
    int r = run_child_trap(argv[0]);
    if (r != 0) { printf("RESULT: the trap does not work here (see above); no litmus test.\n"); return 1; }
    return litmus_main(40000000L);
}
