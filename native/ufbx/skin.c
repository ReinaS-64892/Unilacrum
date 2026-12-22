#include "ufbx.h"
#include <limits.h>

#ifdef _WIN32
#define UL_API __declspec(dllexport)
#else
#define UL_API __attribute__((visibility("default")))
#endif

static ufbx_mesh *mesh_at(ufbx_scene *s, int m) {
    return s && (size_t)m < s->meshes.count ? s->meshes.data[m] : NULL;
}

static ufbx_skin_deformer *skin_at(ufbx_scene *s, int m) {
    ufbx_mesh *mesh = mesh_at(s, m);
    return mesh && mesh->skin_deformers.count == 1 ? mesh->skin_deformers.data[0] : NULL;
}

UL_API int ul_bones(ufbx_scene *s, int m) {
    ufbx_skin_deformer *skin = skin_at(s, m);
    if (!skin || skin->clusters.count > INT_MAX ||
        skin->skinning_method != UFBX_SKINNING_METHOD_LINEAR) return -1;
    return (int)skin->clusters.count;
}

UL_API int ul_bone(ufbx_scene *s, int m, int i, float *matrix) {
    ufbx_skin_deformer *skin = skin_at(s, m);
    if (!skin || (size_t)i >= skin->clusters.count || !matrix) return -1;
    ufbx_skin_cluster *c = skin->clusters.data[i];
    if (!c->bone_node) return -1;
    for (int j = 0; j < 12; j++) matrix[j] = (float)c->geometry_to_bone.v[j];
    return (int)c->bone_node->typed_id;
}

// Query the required capacity first, then copy all influences without truncation.
UL_API int ul_weights(ufbx_scene *s, int m, int vertex, int cap, int *bones, float *weights) {
    ufbx_skin_deformer *skin = skin_at(s, m);
    if (!skin || (size_t)vertex >= skin->vertices.count || cap < 0) return -1;
    ufbx_skin_vertex v = skin->vertices.data[vertex];
    if (v.num_weights > INT_MAX || (size_t)v.weight_begin + v.num_weights > skin->weights.count) return -1;
    if (cap >= (int)v.num_weights && bones && weights) {
        for (size_t i = 0; i < v.num_weights; i++) {
            ufbx_skin_weight weight = skin->weights.data[v.weight_begin + i];
            bones[i] = (int)weight.cluster_index;
            weights[i] = (float)weight.weight;
        }
    }
    return (int)v.num_weights;
}

static ufbx_blend_deformer *blend_at(ufbx_scene *s, int m, int d) {
    ufbx_mesh *mesh = mesh_at(s, m);
    return mesh && (size_t)d < mesh->blend_deformers.count ? mesh->blend_deformers.data[d] : NULL;
}

UL_API int ul_shapes(ufbx_scene *s, int m, int d) {
    ufbx_blend_deformer *blend = blend_at(s, m, d);
    return blend ? (int)blend->channels.count : -1;
}

static ufbx_blend_channel *shape_at(ufbx_scene *s, int m, int d, int shape) {
    ufbx_blend_deformer *blend = blend_at(s, m, d);
    return blend && (size_t)shape < blend->channels.count ? blend->channels.data[shape] : NULL;
}

UL_API const char *ul_shape(ufbx_scene *s, int m, int d, int shape, int *frames, float *weight) {
    ufbx_blend_channel *channel = shape_at(s, m, d, shape);
    if (!channel || !frames || !weight) return NULL;
    *frames = (int)channel->keyframes.count;
    *weight = (float)(channel->weight * 100);
    return channel->name.data;
}

UL_API int ul_frame(ufbx_scene *s, int m, int d, int shape, int frame, float *weight,
                    int count, const int *vertices, float *xyz) {
    ufbx_blend_channel *channel = shape_at(s, m, d, shape);
    if (!channel || (size_t)frame >= channel->keyframes.count || count < 0 ||
        !vertices || !xyz || !weight) return 0;
    ufbx_blend_keyframe key = channel->keyframes.data[frame];
    *weight = (float)(key.target_weight * 100);
    for (int i = 0; i < count; i++) {
        ufbx_vec3 v = ufbx_get_blend_shape_vertex_offset(key.shape, vertices[i]);
        *xyz++ = (float)v.x;
        *xyz++ = (float)v.y;
        *xyz++ = (float)v.z;
    }
    return 1;
}
