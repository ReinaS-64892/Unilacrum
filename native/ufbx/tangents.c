#include "mikktspace.h"
#include <limits.h>
#include <math.h>
#include <string.h>

#ifdef _WIN32
#define UL_API __declspec(dllexport)
#else
#define UL_API __attribute__((visibility("default")))
#endif

typedef struct {
    int count;
    const int *indices;
    const float *positions, *normals, *uv;
    float *out;
} tangent_mesh;

static const tangent_mesh *get_mesh(const SMikkTSpaceContext *ctx) {
    return ctx->m_pUserData;
}
static int face_count(const SMikkTSpaceContext *ctx) {
    return get_mesh(ctx)->count / 3;
}
static int face_size(const SMikkTSpaceContext *ctx, int face) {
    (void)ctx; (void)face;
    return 3;
}
static void position(const SMikkTSpaceContext *ctx, float *dst, int f, int v) {
    const tangent_mesh *m = get_mesh(ctx);
    memcpy(dst, m->positions + 3*m->indices[3*f+v], 3*sizeof(float));
}
static void normal(const SMikkTSpaceContext *ctx, float *dst, int f, int v) {
    const tangent_mesh *m = get_mesh(ctx);
    memcpy(dst, m->normals + 3*m->indices[3*f+v], 3*sizeof(float));
}
static void texcoord(const SMikkTSpaceContext *ctx, float *dst, int f, int v) {
    const tangent_mesh *m = get_mesh(ctx);
    memcpy(dst, m->uv + 2*m->indices[3*f+v], 2*sizeof(float));
}
static void write_tangent(const SMikkTSpaceContext *ctx, const float *xyz, float sign, int f, int v) {
    float *dst = get_mesh(ctx)->out + 4*(3*f+v);
    memcpy(dst, xyz, 3*sizeof(float));
    dst[3] = sign;
}

// Results are indexed by triangle corner. Do not overwrite a shared vertex.
UL_API int ul_mikk(int vertices, int count, const int *indices, const float *positions,
                   const float *normals, const float *uv, float *out) {
    if (vertices < 1 || vertices > INT_MAX/3 || count < 3 || count % 3 || count > INT_MAX/4 ||
        !indices || !positions || !normals || !uv || !out) return 0;
    for (int i = 0; i < count; i++)
        if ((unsigned)indices[i] >= (unsigned)vertices) return 0;
    for (int i = 0; i < vertices * 3; i++)
        if (!isfinite(positions[i]) || !isfinite(normals[i])) return 0;
    for (int i = 0; i < vertices * 2; i++)
        if (!isfinite(uv[i])) return 0;

    tangent_mesh mesh = {count, indices, positions, normals, uv, out};
    SMikkTSpaceInterface api = {face_count, face_size, position, normal, texcoord, write_tangent, NULL};
    SMikkTSpaceContext ctx = {&api, &mesh};
    return genTangSpaceDefault(&ctx);
}
