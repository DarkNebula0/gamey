// litmus32.exe: the memory-ordering (message passing) litmus test as a 32-bit x86 Windows program.
// Run it through FEX-Emu on Apple silicon Wine in different FEX settings:
//   x86 forbids r1=1,r2=0, so any hit means the emulation let the ARM hardware reorder the guest's memory accesses.
// Build:  i686-w64-mingw32-clang -O2 -o litmus32.exe litmus32.c      Run: litmus32.exe [iterations]
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <windows.h>

static _Atomic int x_ __attribute__((aligned(256)));   // different cache lines
static _Atomic int y_ __attribute__((aligned(256)));
static _Atomic int go_, reader_go_, done_, reader_done_;
static int r1_, r2_, stop_;
static long iterations_;

#define BARRIER() __asm__ volatile("" ::: "memory")

static DWORD WINAPI writer(LPVOID arg)
{
    (void)arg;
    for (long i = 1; i <= iterations_; i++) {
        while (atomic_load_explicit(&go_, memory_order_acquire) != i) { if (stop_) return 0; }
        atomic_store_explicit(&x_, 1, memory_order_relaxed); BARRIER();
        atomic_store_explicit(&y_, 1, memory_order_relaxed);
        atomic_store_explicit(&done_, 1, memory_order_release);
    }
    return 0;
}

static DWORD WINAPI reader(LPVOID arg)
{
    (void)arg;
    for (long i = 1; i <= iterations_; i++) {
        while (atomic_load_explicit(&reader_go_, memory_order_acquire) != i) { if (stop_) return 0; }
        int a = atomic_load_explicit(&y_, memory_order_relaxed); BARRIER();
        int b = atomic_load_explicit(&x_, memory_order_relaxed);
        r1_ = a; r2_ = b;
        atomic_store_explicit(&reader_done_, 1, memory_order_release);
    }
    return 0;
}

int main(int argc, char **argv)
{
    iterations_ = argc > 1 ? atol(argv[1]) : 5000000L;
    HANDLE w = CreateThread(NULL, 0, writer, NULL, 0, NULL), r = CreateThread(NULL, 0, reader, NULL, 0, NULL);
    long weak = 0;
    DWORD t0 = GetTickCount();
    for (long i = 1; i <= iterations_; i++) {
        atomic_store_explicit(&x_, 0, memory_order_relaxed); atomic_store_explicit(&y_, 0, memory_order_relaxed);
        atomic_store_explicit(&done_, 0, memory_order_relaxed); atomic_store_explicit(&reader_done_, 0, memory_order_relaxed);
        atomic_thread_fence(memory_order_seq_cst);
        atomic_store_explicit(&go_, (int)i, memory_order_release);
        atomic_store_explicit(&reader_go_, (int)i, memory_order_release);
        while (!atomic_load_explicit(&done_, memory_order_acquire) || !atomic_load_explicit(&reader_done_, memory_order_acquire)) { }
        if (r1_ == 1 && r2_ == 0) weak++;
    }
    stop_ = 1;
    WaitForSingleObject(w, INFINITE); WaitForSingleObject(r, INFINITE);
    printf("LITMUS32 iterations=%ld reordered(r1=1,r2=0)=%ld seconds=%.1f\n", iterations_, weak, (GetTickCount() - t0) / 1000.0);
    fflush(stdout);
    return 0;
}
