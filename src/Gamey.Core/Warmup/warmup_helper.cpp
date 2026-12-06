// Gamey shader warm-up helper (Windows program, built with llvm-mingw and run inside the bottle).
//
// Replays recorded DirectX 11 pipelines so that D3DMetal compiles them (and keeps the result in its persistent per-exe
// cache) before the game needs them. It must be started under the SAME FILE NAME as the game (cache identity), from a
// folder of Gamey's, and as ONE process: the caches are written per process at exit, so several processes would lose each
// other's entries. Parallelism comes from threads, each with its own device.
//
//   usage: warmup_helper.exe <record dir> <threads> <shard> <shards> [max seconds] [result file]
//
// <record dir> holds keys-*.tsv (one pipeline per line: vs-hash, ps-hash, 8 colour formats, blend desc hex or "-",
// vertex layout "NAME:index:format:slot:offset:class:step;..." or "-", first-draw ms) and <hash>.dxbc files.
// Pipeline i belongs to shard i % <shards>. After <max seconds> no new pipeline is started and the process ends normally.
#include <windows.h>
#include <d3d11.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <atomic>
#include <map>
#include <set>
#include <string>
#include <vector>

struct Key { std::string vs, ps, blend, layout; unsigned rt[8]; unsigned ds; };
static std::vector<Key> keys;
static std::string dir;
static CRITICAL_SECTION codeLock;
static std::map<std::string, std::vector<unsigned char>> code;
static std::atomic<size_t> nextKey{0};
static std::atomic<int> okCount{0}, failCount{0}, missingCount{0}, rtFailCount{0}, slowCount{0};
static std::atomic<long> maxMicros{0};
static double deadline = 0;

static double nowSec() { LARGE_INTEGER f, c; QueryPerformanceFrequency(&f); QueryPerformanceCounter(&c); return (double)c.QuadPart / (double)f.QuadPart; }

static bool loadCode(const std::string &hash, std::vector<unsigned char> &out)
{
    EnterCriticalSection(&codeLock);
    auto it = code.find(hash);
    if (it != code.end()) { out = it->second; LeaveCriticalSection(&codeLock); return !out.empty(); }
    LeaveCriticalSection(&codeLock);
    std::vector<unsigned char> data;
    FILE *f = fopen((dir + "\\" + hash + ".dxbc").c_str(), "rb");
    if (f) { unsigned char buf[65536]; size_t n; while ((n = fread(buf, 1, sizeof buf, f)) > 0) data.insert(data.end(), buf, buf + n); fclose(f); }
    EnterCriticalSection(&codeLock); code[hash] = data; LeaveCriticalSection(&codeLock);
    out = data; return !out.empty();
}

static std::vector<std::string> split(const std::string &s, char c)
{
    std::vector<std::string> v; size_t a = 0;
    for (;;) { size_t b = s.find(c, a); v.push_back(s.substr(a, b == std::string::npos ? std::string::npos : b - a)); if (b == std::string::npos) break; a = b + 1; }
    return v;
}

static void readKeys()
{
    std::set<std::string> seen;
    WIN32_FIND_DATAA fd; HANDLE h = FindFirstFileA((dir + "\\keys-*.tsv").c_str(), &fd);
    if (h == INVALID_HANDLE_VALUE) return;
    do
    {
        FILE *f = fopen((dir + "\\" + fd.cFileName).c_str(), "r"); if (!f) continue;
        static char line[4096];
        while (fgets(line, sizeof line, f))
        {
            std::string l(line); while (!l.empty() && (l.back() == '\n' || l.back() == '\r')) l.pop_back();
            std::vector<std::string> p = split(l, '\t'); if (p.size() < 5) continue;
            std::string id = p[0] + "|" + p[1] + "|" + p[2] + "|" + p[3] + "|" + p[4];     // the same pipeline recorded twice counts once
            if (!seen.insert(id).second) continue;
            Key k; k.vs = p[0]; k.ps = p[1]; k.blend = p[3]; k.layout = p[4];
            std::vector<std::string> r = split(p[2], ','); for (int i = 0; i < 8; i++) k.rt[i] = i < (int)r.size() ? (unsigned)strtoul(r[i].c_str(), NULL, 10) : 0;
            k.ds = r.size() > 8 ? (unsigned)strtoul(r[8].c_str(), NULL, 10) : 0;
            keys.push_back(k);
        }
        fclose(f);
    } while (FindNextFileA(h, &fd));
    FindClose(h);
}

static int hexv(char c) { return c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1; }

struct Worker
{
    ID3D11Device *dev = NULL; ID3D11DeviceContext *ctx = NULL; ID3D11RasterizerState *rast = NULL; ID3D11Buffer *vb = NULL; ID3D11Query *query = NULL;
    std::map<std::string, ID3D11VertexShader *> vs; std::map<std::string, ID3D11PixelShader *> ps;
    std::map<unsigned, ID3D11RenderTargetView *> rtv; std::map<unsigned, ID3D11DepthStencilView *> dsv; std::map<std::string, ID3D11InputLayout *> layouts; std::map<std::string, ID3D11BlendState *> blends;

    bool init()
    {
        D3D_FEATURE_LEVEL fl;
        if (FAILED(D3D11CreateDevice(NULL, D3D_DRIVER_TYPE_HARDWARE, NULL, 0, NULL, 0, D3D11_SDK_VERSION, &dev, &fl, &ctx))) return false;
        D3D11_RASTERIZER_DESC rs = {}; rs.FillMode = D3D11_FILL_SOLID; rs.CullMode = D3D11_CULL_NONE; rs.DepthClipEnable = TRUE; rs.ScissorEnable = TRUE;
        dev->CreateRasterizerState(&rs, &rast);
        static unsigned char zeros[4096]; D3D11_BUFFER_DESC bd = { sizeof zeros, D3D11_USAGE_IMMUTABLE, D3D11_BIND_VERTEX_BUFFER, 0, 0, 0 }; D3D11_SUBRESOURCE_DATA sd = { zeros, 0, 0 };
        dev->CreateBuffer(&bd, &sd, &vb);
        D3D11_QUERY_DESC qd = { D3D11_QUERY_EVENT, 0 }; dev->CreateQuery(&qd, &query);
        return true;
    }

    ID3D11RenderTargetView *target(unsigned fmt)
    {
        auto it = rtv.find(fmt); if (it != rtv.end()) return it->second;
        D3D11_TEXTURE2D_DESC td = { 16, 16, 1, 1, (DXGI_FORMAT)fmt, { 1, 0 }, D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET, 0, 0 };
        ID3D11Texture2D *t = NULL; ID3D11RenderTargetView *v = NULL;
        if (SUCCEEDED(dev->CreateTexture2D(&td, NULL, &t))) { if (FAILED(dev->CreateRenderTargetView(t, NULL, &v))) v = NULL; t->Release(); }
        rtv[fmt] = v; return v;
    }

    ID3D11DepthStencilView *depth(unsigned fmt)
    {
        auto it = dsv.find(fmt); if (it != dsv.end()) return it->second;
        D3D11_TEXTURE2D_DESC td = { 16, 16, 1, 1, (DXGI_FORMAT)fmt, { 1, 0 }, D3D11_USAGE_DEFAULT, D3D11_BIND_DEPTH_STENCIL, 0, 0 };
        ID3D11Texture2D *t = NULL; ID3D11DepthStencilView *v = NULL;
        if (SUCCEEDED(dev->CreateTexture2D(&td, NULL, &t))) { if (FAILED(dev->CreateDepthStencilView(t, NULL, &v))) v = NULL; t->Release(); }
        dsv[fmt] = v; return v;
    }

    // true: a draw was issued and finished; false: the key could not be replayed
    const char *why = "";                                        // what stopped the last replay
    bool replay(const Key &k, bool &missing, bool &rtfail)
    {
        std::vector<unsigned char> vc, pc; missing = rtfail = false;
        if (!loadCode(k.vs, vc) || !loadCode(k.ps, pc)) { missing = true; return false; }
        ID3D11VertexShader *&v = vs[k.vs]; if (!v && FAILED(dev->CreateVertexShader(vc.data(), vc.size(), NULL, &v))) { v = NULL; why = "vertex shader rejected"; return false; }
        ID3D11PixelShader *&p = ps[k.ps]; if (!p && FAILED(dev->CreatePixelShader(pc.data(), pc.size(), NULL, &p))) { p = NULL; why = "pixel shader rejected"; return false; }
        if (!v || !p) { why = "shader rejected earlier"; return false; }

        ID3D11InputLayout *il = NULL; unsigned maxSlot = 0;
        if (k.layout != "-" && !k.layout.empty())      // an empty layout (vertex id only) is a valid pipeline
        {
            std::string id = k.vs + "/" + k.layout; auto it = layouts.find(id);
            std::vector<std::string> names; std::vector<D3D11_INPUT_ELEMENT_DESC> el;
            std::vector<std::string> parts = split(k.layout, ';'); names.reserve(parts.size());
            for (auto &part : parts)
            {
                std::vector<std::string> f = split(part, ':'); if (f.size() < 7) { why = "layout text"; return false; }
                names.push_back(f[0]);
                D3D11_INPUT_ELEMENT_DESC e = {}; e.SemanticIndex = (UINT)strtoul(f[1].c_str(), NULL, 10); e.Format = (DXGI_FORMAT)strtoul(f[2].c_str(), NULL, 10);
                e.InputSlot = (UINT)strtoul(f[3].c_str(), NULL, 10); e.AlignedByteOffset = (UINT)strtoul(f[4].c_str(), NULL, 10);
                e.InputSlotClass = (D3D11_INPUT_CLASSIFICATION)strtoul(f[5].c_str(), NULL, 10); e.InstanceDataStepRate = (UINT)strtoul(f[6].c_str(), NULL, 10);
                if (e.InputSlot > maxSlot) maxSlot = e.InputSlot;
                el.push_back(e);
            }
            for (size_t i = 0; i < el.size(); i++) el[i].SemanticName = names[i].c_str();
            if (it != layouts.end()) il = it->second;
            else { if (FAILED(dev->CreateInputLayout(el.data(), (UINT)el.size(), vc.data(), vc.size(), &il))) il = NULL; layouts[id] = il; }
            if (!il) { why = "input layout rejected"; return false; }
        }

        ID3D11BlendState *bs = NULL;
        if (k.blend != "-" && k.blend.size() == 528)
        {
            auto it = blends.find(k.blend);
            if (it != blends.end()) bs = it->second;
            else
            {
                D3D11_BLEND_DESC bd; unsigned char *b = (unsigned char *)&bd; static_assert(sizeof(D3D11_BLEND_DESC) == 264, "blend desc layout");
                for (int i = 0; i < 264; i++) b[i] = (unsigned char)(hexv(k.blend[2 * i]) * 16 + hexv(k.blend[2 * i + 1]));
                if (FAILED(dev->CreateBlendState(&bd, &bs))) bs = NULL; blends[k.blend] = bs;
            }
            if (!bs) { why = "blend state rejected"; return false; }
        }

        ID3D11RenderTargetView *rts[8] = {}; int n = 0;
        for (int i = 0; i < 8; i++) if (k.rt[i]) { rts[i] = target(k.rt[i]); if (!rts[i]) { rtfail = true; why = "colour format"; return false; } n = i + 1; }

        ID3D11DepthStencilView *ds = NULL; if (k.ds) { ds = depth(k.ds); if (!ds) { rtfail = true; why = "depth format"; return false; } }
        ctx->IASetInputLayout(il); ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        for (unsigned s = 0; s <= maxSlot && s < 16; s++) { UINT stride = 64, off = 0; ctx->IASetVertexBuffers(s, 1, &vb, &stride, &off); }
        ctx->VSSetShader(v, NULL, 0); ctx->PSSetShader(p, NULL, 0);
        ctx->OMSetBlendState(bs, NULL, 0xffffffff); ctx->OMSetRenderTargets(n, rts, ds);
        ctx->RSSetState(rast); D3D11_VIEWPORT vp = { 0, 0, 16, 16, 0, 1 }; ctx->RSSetViewports(1, &vp); D3D11_RECT sc = { 0, 0, 0, 0 }; ctx->RSSetScissorRects(1, &sc);
        ctx->Draw(3, 0);                                              // empty scissor: compiles the pipeline, shades nothing
        ctx->End(query); ctx->Flush(); BOOL done = FALSE;
        while (ctx->GetData(query, &done, sizeof done, 0) != S_OK || !done) Sleep(0);
        return true;
    }
};

static DWORD WINAPI threadMain(LPVOID arg)
{
    int shard = ((int *)arg)[0], shards = ((int *)arg)[1];
    Worker w; if (!w.init()) { failCount += 1; return 1; }
    for (;;)
    {
        size_t i = nextKey.fetch_add(1);
        if (i >= keys.size()) break;
        if ((int)(i % (size_t)shards) != shard) continue;
        if (deadline > 0 && nowSec() > deadline) break;
        bool missing, rtfail; double t1 = nowSec();
        bool done = w.replay(keys[i], missing, rtfail);
        long us = (long)((nowSec() - t1) * 1e6); if (done) { if (us > 20000) slowCount += 1; long m = maxMicros.load(); while (us > m && !maxMicros.compare_exchange_weak(m, us)) {} }
        if (done) okCount += 1;
        else if (missing) missingCount += 1;
        else if (rtfail) rtFailCount += 1;
        else
        {
            if (getenv("WARMUP_WHY")) printf("fail %s | VS %s PS %s rt %u,%u ds %u layout %s\n", w.why, keys[i].vs.c_str(), keys[i].ps.c_str(), keys[i].rt[0], keys[i].rt[1], keys[i].ds, keys[i].layout.c_str());
            failCount += 1;
        }
    }
    return 0;
}

int main(int argc, char **argv)
{
    if (argc < 5) { printf("usage: warmup_helper <record dir> <threads> <shard> <shards> [max seconds] [result file]\n"); return 2; }
    dir = argv[1]; int threads = atoi(argv[2]), shard[2] = { atoi(argv[3]), atoi(argv[4]) };
    if (threads < 1) threads = 1; if (threads > 16) threads = 16; if (shard[1] < 1) shard[1] = 1;
    double budget = argc > 5 ? atof(argv[5]) : 0; const char *result = argc > 6 ? argv[6] : NULL;
    InitializeCriticalSection(&codeLock);
    double t0 = nowSec(); if (budget > 0) deadline = t0 + budget;
    readKeys();
    size_t mine = 0; for (size_t i = 0; i < keys.size(); i++) if ((int)(i % (size_t)shard[1]) == shard[0]) mine++;
    printf("warm-up: %zu pipelines recorded, %zu in shard %d/%d, %d threads\n", keys.size(), mine, shard[0], shard[1], threads);
    HANDLE th[16];
    for (int t = 0; t < threads; t++) th[t] = CreateThread(NULL, 0, threadMain, shard, 0, NULL);
    WaitForMultipleObjects(threads, th, TRUE, INFINITE);
    double secs = nowSec() - t0;
    printf("warm-up: compiled %d, shaders missing %d, render target format unsupported %d, failed %d in %.1f s (%d took over 20 ms, slowest %.0f ms)\n", okCount.load(), missingCount.load(), rtFailCount.load(), failCount.load(), secs, slowCount.load(), maxMicros.load() / 1000.0);
    if (result) { FILE *f = fopen(result, "w"); if (f) { fprintf(f, "ok=%d\nmissing=%d\nrtfail=%d\nfailed=%d\nrecorded=%zu\nshard=%zu\nseconds=%.1f\nslow=%d\nmaxms=%.0f\n", okCount.load(), missingCount.load(), rtFailCount.load(), failCount.load(), keys.size(), mine, secs, slowCount.load(), maxMicros.load() / 1000.0); fclose(f); } }
    return 0;
}
