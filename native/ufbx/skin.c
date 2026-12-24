#include "ufbx.h"
#include <limits.h>
#include <string.h>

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
    // The Editor uses an explicit property, but ignores a standalone FBX
    // DeformPercent field (ufbx promotes that field to a value without flags).
    const ufbx_prop *prop = ufbx_find_prop(&channel->props, UFBX_DeformPercent);
    *weight = prop && (prop->flags & (UFBX_PROP_FLAG_VALUE_REAL | UFBX_PROP_FLAG_VALUE_INT))
        ? (float)prop->value_real : 0.0f;
    if (!channel->name.length && channel->keyframes.count) {
        const ufbx_blend_shape *first = channel->keyframes.data[0].shape;
        if (first && first->name.length) return first->name.data;
    }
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

// Shape offsets are sparse and indexed by FBX control vertex, not by corner.
UL_API int ul_frame_normals(ufbx_scene *s, int m, int d, int shape, int frame,
                            int count, const int *vertices, float *xyz) {
    ufbx_blend_channel *channel = shape_at(s, m, d, shape);
    if (!channel || (size_t)frame >= channel->keyframes.count || count < 0 ||
        !vertices || !xyz) return -1;
    const ufbx_blend_shape *key = channel->keyframes.data[frame].shape;
    if (!key || !key->normal_offsets.count) return 0;
    for (int i = 0; i < count; ++i) {
        uint32_t index = ufbx_get_blend_shape_offset_index(key, vertices[i]);
        ufbx_vec3 v = {0};
        if (index != UFBX_NO_INDEX) {
            if (index >= key->normal_offsets.count) return -1;
            v = key->normal_offsets.data[index];
        }
        *xyz++ = (float)v.x;
        *xyz++ = (float)v.y;
        *xyz++ = (float)v.z;
    }
    return 1;
}

// Compare sparse offsets only for coincident control points that could weld.
// Missing entries and explicit zero vectors are equivalent.
static int same_offset(ufbx_vec3_list offsets, uint32_t a, uint32_t b) {
    ufbx_vec3 x = {0}, y = {0};
    if (a != UFBX_NO_INDEX) {
        if (a >= offsets.count) return 0;
        x = offsets.data[a];
    }
    if (b != UFBX_NO_INDEX) {
        if (b >= offsets.count) return 0;
        y = offsets.data[b];
    }
    return x.x == y.x && x.y == y.y && x.z == y.z;
}

UL_API int ul_same_shapes(ufbx_scene *s, int m, int a, int b, int normals) {
    ufbx_mesh *mesh = mesh_at(s, m);
    if (!mesh || (size_t)a >= mesh->num_vertices || (size_t)b >= mesh->num_vertices) return 0;
    for (size_t d = 0; d < mesh->blend_deformers.count; d++) {
        const ufbx_blend_deformer *blend = mesh->blend_deformers.data[d];
        for (size_t c = 0; c < blend->channels.count; c++) {
            const ufbx_blend_channel *channel = blend->channels.data[c];
            for (size_t i = 0; i < channel->keyframes.count; i++) {
                const ufbx_blend_shape *shape = channel->keyframes.data[i].shape;
                if (!shape) return 0;
                uint32_t x = ufbx_get_blend_shape_offset_index(shape, a);
                uint32_t y = ufbx_get_blend_shape_offset_index(shape, b);
                if (x == y) continue;
                if (!same_offset(shape->position_offsets, x, y)) return 0;
                if (normals && shape->normal_offsets.count && !same_offset(shape->normal_offsets, x, y)) return 0;
            }
        }
    }
    return 1;
}

static ufbx_anim_stack *stack_at(ufbx_scene *s, int i) {
    return s && (size_t)i < s->anim_stacks.count ? s->anim_stacks.data[i] : NULL;
}

UL_API const char *ul_clip(ufbx_scene *s, int i, double *info) {
    ufbx_anim_stack *stack = stack_at(s, i);
    if (!stack || !info) return NULL;
    info[0] = stack->time_begin;
    info[1] = stack->time_end;
    info[2] = s->settings.frames_per_second;
    return stack->name.data;
}

// A curve node can contain defaults without a single key. Custom properties
// on a model also do not imply a transform track.
static bool keyed_property(const ufbx_anim_prop *prop, bool transform) {
    const char *name = prop->prop_name.data;
    if (!prop->anim_value || !name) return false;
    if (transform) {
        if (strcmp(name, UFBX_Lcl_Translation) && strcmp(name, UFBX_Lcl_Rotation) &&
            strcmp(name, UFBX_Lcl_Scaling) && strcmp(name, UFBX_PreRotation) &&
            strcmp(name, UFBX_PostRotation) && strcmp(name, UFBX_RotationPivot) &&
            strcmp(name, UFBX_ScalingPivot) && strcmp(name, UFBX_RotationOffset) &&
            strcmp(name, UFBX_ScalingOffset)) return false;
    } else if (strcmp(name, UFBX_DeformPercent)) return false;
    for (size_t k = 0; k < 3; k++) {
        const ufbx_anim_curve *curve = prop->anim_value->curves[k];
        if (curve && curve->keyframes.count) return true;
    }
    return false;
}

// A renderer can inherit an animated property even when its own node is static.
// Direct visibility keys hold their value until the next key on the import grid.
// Inherited values use the parent's evaluated curve.
static int sample_visibility(const ufbx_anim_stack *stack, const ufbx_node *target, double time, float *out)
{
    double value = 1;
    bool keyed = false;
    for (const ufbx_node *node = target; node; node = node->parent) {
        bool animated = false;
        double previous = 0;
        for (size_t i = 0; i < stack->layers.count; ++i) {
            const ufbx_anim_prop *prop = ufbx_find_anim_prop(stack->layers.data[i], &node->element, "Visibility");
            if (!prop || !prop->anim_value) continue;
            const ufbx_anim_curve *curve = prop->anim_value->curves[0];
            if (!curve || !curve->keyframes.count) continue;
            if (!out) return 1;
            if (node == target) {
                const ufbx_keyframe *keys = curve->keyframes.data;
                size_t lo = 0, hi = curve->keyframes.count;
                while (lo < hi) {
                    size_t mid = lo + (hi - lo) / 2;
                    if (keys[mid].time <= time + 1e-9) lo = mid + 1;
                    else hi = mid;
                }
                double held = lo ? keys[lo - 1].time : time;
                if (!animated || held > previous) previous = held;
            }
            animated = true;
        }
        if (animated) {
            keyed = true;
            value *= ufbx_evaluate_prop(stack->anim, &node->element, "Visibility",
                node == target ? previous : time).value_real;
        } else if (out) {
            value *= ufbx_find_real(&node->props, "Visibility", 1);
        }
        if (!ufbx_find_bool(&node->props, "Visibility Inheritance", true)) break;
    }
    if (out) out[0] = (float)value;
    return keyed ? 1 : 0;
}

// Channel numbers match AnimatedProperty. Read only the keyed color component.
static int sample_attribute(const ufbx_anim_stack *stack, const ufbx_node *node,
                            int channel, double time, float *out)
{
    static const char *const names[] = {
        NULL, "Intensity", "Color", "Color", "Color", "OuterAngle", "FarAttenuationEnd",
        "FocalLength", "FocusDistance", "FilmWidth", "FilmHeight", "FilmOffsetX", "FilmOffsetY",
        "NearPlane", "FarPlane", "FieldOfView", "FieldOfView"
    };
    if (channel <= 0 || (size_t)channel >= sizeof(names) / sizeof(names[0])) return -1;
    const ufbx_element *element = channel <= 6
        ? (node->light ? &node->light->element : NULL)
        : (node->camera ? &node->camera->element : NULL);
    if (!element) return -1;
    const char *name = names[channel];
    if (channel >= 15) {
        int64_t mode = ufbx_find_int(&node->camera->props, "ApertureMode", 3);
        if (mode == 0) return 0;
        if (mode == 3) {
            if (channel == 16) return 0;
            name = "FocalLength";
        }
    }
    int axis = channel >= 2 && channel <= 4 ? channel - 2 : 0;
    if (!out) {
        for (size_t i = 0; i < stack->layers.count; i++) {
            const ufbx_anim_prop *prop = ufbx_find_anim_prop(stack->layers.data[i], element, name);
            if (!prop || !prop->anim_value) continue;
            const ufbx_anim_curve *curve = prop->anim_value->curves[axis];
            if (curve && curve->keyframes.count) return 1;
        }
        return 0;
    }
    ufbx_prop value = ufbx_evaluate_prop(stack->anim, element, name, time);
    out[0] = (float)value.value_vec3.v[axis];
    if (channel == 11 || channel == 12) {
        ufbx_prop film = ufbx_evaluate_prop(stack->anim, element, names[channel - 2], time);
        out[1] = (float)film.value_real;
    }
    return 1;
}

// d = -3 samples a light or camera, -2 samples visibility, -1 a transform, otherwise a mesh blend channel.
// A null output queries whether any layer keys this target.
UL_API int ul_sample_v4(ufbx_scene *s, int i, int target, int d, int c, double time, float *out) {
    ufbx_anim_stack *stack = stack_at(s, i);
    if (!stack) return -1;
    ufbx_node *node = d < 0 && (size_t)target < s->nodes.count ? s->nodes.data[target] : NULL;
    ufbx_blend_channel *channel = d >= 0 ? shape_at(s, target, d, c) : NULL;
    if (!node && !channel) return -1;
    if (d == -3) return sample_attribute(stack, node, c, time, out);
    if (d == -2) return sample_visibility(stack, node, time, out);
    if (!out) {
        const ufbx_element *element = node ? &node->element : &channel->element;
        for (size_t j = 0; j < stack->layers.count; j++) {
            ufbx_anim_prop_list props = ufbx_find_anim_props(stack->layers.data[j], element);
            for (size_t k = 0; k < props.count; k++)
                if (keyed_property(&props.data[k], node != NULL)) return 1;
        }
        return 0;
    }
    if (node) {
        ufbx_transform t = ufbx_evaluate_transform(stack->anim, node, time);
        for (int j = 0; j < 3; j++) {
            out[j] = (float)t.translation.v[j];
            out[j+7] = (float)t.scale.v[j];
        }
        for (int j = 0; j < 4; j++) out[j+3] = (float)t.rotation.v[j];
    } else {
        out[0] = (float)(100.0 * ufbx_evaluate_blend_weight(stack->anim, channel, time));
    }
    return 1;
}
