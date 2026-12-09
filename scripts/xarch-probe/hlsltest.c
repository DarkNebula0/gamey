// Compiles small legacy HLSL shaders with Wine's d3dcompiler (vkd3d-shader) and reports the result.
#include <windows.h>
#include <stdio.h>
typedef HRESULT (WINAPI *PFN)(const void*, SIZE_T, const char*, const void*, void*, const char*, const char*, UINT, UINT, void**, void**);
typedef struct { void **vt; } Blob;
static const char *loop_vs =
 "uniform int n;\n"
 "float4 main(float4 p : POSITION) : POSITION {\n"
 "  float4 r = p;\n"
 "  for (int i = 0; i < n; i++) r += float4(i, 0, 0, 0);\n"
 "  return r;\n"
 "}\n";
static const char *vspec_ps =
 "sampler2D bump : register(s0);\n"
 "float4 main(float4 c : TEXCOORD0) : COLOR { return tex2D(bump, c.xy); }\n";
static void run(PFN f, const char *name, const char *src, const char *target)
{
    Blob *code = NULL, *err = NULL;
    HRESULT hr = f(src, strlen(src), name, NULL, NULL, "main", target, 0x1000 /* backwards compat */, 0, (void **)&code, (void **)&err);
    printf("%-28s %-6s hr=0x%08lx", name, target, (unsigned long)hr);
    if (err) { typedef void *(WINAPI *GP)(Blob*); typedef SIZE_T (WINAPI *GS)(Blob*); void *p = ((GP)err->vt[3])(err); printf("  msg: %.120s", (char *)p); }
    printf("\n");
}
int main(void)
{
    HMODULE m = LoadLibraryA("d3dcompiler_47.dll");
    PFN f = m ? (PFN)GetProcAddress(m, "D3DCompile") : NULL;
    if (!f) { printf("no D3DCompile\n"); return 1; }
    run(f, "loop_bounded_by_int_uniform", loop_vs, "vs_2_0");
    run(f, "simple_texture_ps", vspec_ps, "ps_2_0");
    return 0;
}
