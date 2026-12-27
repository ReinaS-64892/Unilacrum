// SPDX-License-Identifier: AGPL-3.0-or-later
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
    int faces;
    const int *starts;
    const int *indices;
    const float *positions, *normals, *uv;
    float *out;
} tangent_mesh;

static const tangent_mesh *get_mesh(const SMikkTSpaceContext *ctx) {
    return ctx->m_pUserData;
}
static int face_count(const SMikkTSpaceContext *ctx) {
    return get_mesh(ctx)->faces;
}
static int face_size(const SMikkTSpaceContext *ctx, int face) {
    const int *starts = get_mesh(ctx)->starts;
    return starts[face+1] - starts[face] == 6 ? 4 : 3;
}
// Render indices for a quad are [0,3,2, 0,2,1]. Pass the unsplit polygon
// [0,3,2,1] to MikkTSpace so it can choose its own tangent-space diagonal.
static int corner(const tangent_mesh *mesh, int face, int vertex) {
    return mesh->starts[face] + (vertex == 3 ? 5 : vertex);
}
static void position(const SMikkTSpaceContext *ctx, float *dst, int f, int v) {
    const tangent_mesh *m = get_mesh(ctx);
    memcpy(dst, m->positions + 3*m->indices[corner(m, f, v)], 3*sizeof(float));
}
static void normal(const SMikkTSpaceContext *ctx, float *dst, int f, int v) {
    const tangent_mesh *m = get_mesh(ctx);
    memcpy(dst, m->normals + 3*m->indices[corner(m, f, v)], 3*sizeof(float));
}
static void texcoord(const SMikkTSpaceContext *ctx, float *dst, int f, int v) {
    const tangent_mesh *m = get_mesh(ctx);
    memcpy(dst, m->uv + 2*m->indices[corner(m, f, v)], 2*sizeof(float));
}
static void write_tangent(const SMikkTSpaceContext *ctx, const float *xyz, float sign, int f, int v) {
    const tangent_mesh *m = get_mesh(ctx);
    float *dst = m->out + 4*corner(m, f, v);
    memcpy(dst, xyz, 3*sizeof(float));
    dst[3] = sign;
    if (face_size(ctx, f) == 4 && (v == 0 || v == 2))
        memcpy(m->out + 4*(m->starts[f] + (v == 0 ? 3 : 4)), dst, 4*sizeof(float));
}

// Results are indexed by triangle corner. Do not overwrite a shared vertex.
UL_API int ul_mikk_faces(int vertices, int count, const int *indices,
                   int faces, const int *starts, const float *positions,
                   const float *normals, const float *uv, float *out) {
    if (vertices < 1 || vertices > INT_MAX/3 || count < 3 || count % 3 || count > INT_MAX/4 ||
        !indices || !positions || !normals || !uv || !out) return 0;
    if (!starts || faces < 1 || faces > count/3 || starts[0] != 0 || starts[faces] != count) return 0;
    for (int i = 0; i < faces; i++) {
        if ((unsigned)starts[i+1] > (unsigned)count) return 0;
        int size = starts[i+1] - starts[i];
        if (size != 3 && size != 6) return 0;
    }
    for (int i = 0; i < count; i++)
        if ((unsigned)indices[i] >= (unsigned)vertices) return 0;
    for (int i = 0; i < vertices * 3; i++)
        if (!isfinite(positions[i]) || !isfinite(normals[i])) return 0;
    for (int i = 0; i < vertices * 2; i++)
        if (!isfinite(uv[i])) return 0;

    tangent_mesh mesh = {faces, starts, indices, positions, normals, uv, out};
    SMikkTSpaceInterface api = {face_count, face_size, position, normal, texcoord, write_tangent, NULL};
    SMikkTSpaceContext ctx = {&api, &mesh};
    return genTangSpaceDefault(&ctx);
}
