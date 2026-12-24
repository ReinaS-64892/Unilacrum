#include <limits.h>
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "ufbx.h"

#if defined(_WIN32)
#define UL_API __declspec(dllexport)
#define UL_CALL __cdecl
#else
#define UL_API __attribute__((visibility("default")))
#define UL_CALL
#endif

static int to_int(size_t value)
{
    return value <= INT_MAX ? (int)value : -1;
}

static bool valid_index(int index, size_t count)
{
    return index >= 0 && (size_t)index < count;
}

static const ufbx_node *get_node(const ufbx_scene *scene, int index)
{
    return scene && valid_index(index, scene->nodes.count) ? scene->nodes.data[index] : NULL;
}

static const ufbx_mesh *get_mesh(const ufbx_scene *scene, int index)
{
    return scene && valid_index(index, scene->meshes.count) ? scene->meshes.data[index] : NULL;
}

static void write_vec3(float *out, ufbx_vec3 value)
{
    out[0] = (float)value.x;
    out[1] = (float)value.y;
    out[2] = (float)value.z;
}

UL_API void *UL_CALL ul_load(const void *bytes, size_t length, char *error, size_t errorCapacity)
{
    if (error && errorCapacity) error[0] = '\0';
    if (!bytes || !length) {
        if (error && errorCapacity) snprintf(error, errorCapacity, "Empty FBX input.");
        return NULL;
    }
    ufbx_load_opts opts = {0};
    opts.file_format = UFBX_FILE_FORMAT_FBX;
    opts.load_external_files = false;
    opts.generate_missing_normals = true;
    opts.geometry_transform_handling = UFBX_GEOMETRY_TRANSFORM_HANDLING_HELPER_NODES;
    ufbx_error detail;
    ufbx_scene *scene = ufbx_load_memory(bytes, length, &opts, &detail);
    if (!scene && error && errorCapacity) {
        ufbx_format_error(error, errorCapacity, &detail);
        error[errorCapacity - 1] = '\0';
    }
    return scene;
}

UL_API void UL_CALL ul_free(void *handle)
{
    if (handle) ufbx_free_scene(handle);
}

UL_API int UL_CALL ul_count(void *handle, int kind)
{
    const ufbx_scene *scene = handle;
    if (!scene) return -1;
    switch (kind) {
    case 0: return to_int(scene->nodes.count);
    case 1: return to_int(scene->meshes.count);
    case 2: return to_int(scene->materials.count);
    case 3: return to_int(scene->anim_stacks.count);
    case 4: return to_int(scene->cameras.count);
    case 5: return to_int(scene->lights.count);
    case 6: return to_int(scene->textures.count);
    default: return -1;
    }
}

static int axis_code(ufbx_coordinate_axis axis)
{
    switch (axis) {
    case UFBX_COORDINATE_AXIS_POSITIVE_X: return 1;
    case UFBX_COORDINATE_AXIS_NEGATIVE_X: return -1;
    case UFBX_COORDINATE_AXIS_POSITIVE_Y: return 2;
    case UFBX_COORDINATE_AXIS_NEGATIVE_Y: return -2;
    case UFBX_COORDINATE_AXIS_POSITIVE_Z: return 3;
    case UFBX_COORDINATE_AXIS_NEGATIVE_Z: return -3;
    default: return 0;
    }
}

UL_API double UL_CALL ul_setting(void *handle, int kind)
{
    const ufbx_scene *scene = handle;
    if (!scene) return 0;
    const ufbx_scene_settings *settings = &scene->settings;
    switch (kind) {
    case 0: return settings->unit_meters;
    case 1: return axis_code(settings->axes.up);
    case 2: return axis_code(settings->axes.right);
    case 3: return axis_code(settings->axes.front);
    default: return 0;
    }
}

UL_API const char *UL_CALL ul_node(void *handle, int index, int *info, float *trs)
{
    const ufbx_node *node = get_node(handle, index);
    if (!node || !info || !trs) return NULL;
    int slots = to_int(node->materials.count);
    if (slots < 0) return NULL;
    info[0] = node->parent ? to_int(node->parent->typed_id) : -1;
    info[1] = node->mesh ? to_int(node->mesh->typed_id) : -1;
    info[2] = slots;
    info[3] = node->is_root;

    const ufbx_transform *transform = &node->local_transform;
    write_vec3(trs, transform->translation);
    trs[3] = (float)transform->rotation.x;
    trs[4] = (float)transform->rotation.y;
    trs[5] = (float)transform->rotation.z;
    trs[6] = (float)transform->rotation.w;
    write_vec3(trs + 7, transform->scale);
    return node->name.data;
}

UL_API int UL_CALL ul_visible(void *handle, int index, int parent_visible)
{
    const ufbx_node *node = get_node(handle, index);
    if (!node) return -1;
    // Fractional visibility still enables the renderer. Avoid integer conversion.
    return ufbx_find_real(&node->props, "Visibility", 1) != 0 &&
        (parent_visible || !ufbx_find_bool(&node->props, "Visibility Inheritance", true));
}

UL_API int UL_CALL ul_slot(void *handle, int index, int slot)
{
    const ufbx_node *node = get_node(handle, index);
    if (!node || !valid_index(slot, node->materials.count)) return -1;
    const ufbx_material *material = node->materials.data[slot];
    return material ? to_int(material->typed_id) : -1;
}

// Keep Shininess separate from ShininessExponent: the Editor ignores the
// latter even when both properties occur on the same material.
UL_API int UL_CALL ul_material_surface(void *handle, int index, float *value, float *bump)
{
    const ufbx_scene *scene = handle;
    if (!scene || !valid_index(index, scene->materials.count) || !value || !bump) return -1;
    const ufbx_material *material = scene->materials.data[index];
    const ufbx_props *props = &material->props;
    *value = (float)ufbx_find_real(props, "Shininess", 0);
    *bump = (float)ufbx_find_real(props, "BumpFactor", 1);
    return material->shader_type == UFBX_SHADER_FBX_PHONG ||
        ufbx_find_prop(props, "Shininess") || ufbx_find_prop(props, "ShininessExponent");
}

UL_API int UL_CALL ul_material_colors(void *handle, int index, int legacy, float *rgba)
{
    const ufbx_scene *scene = handle;
    if (!scene || !valid_index(index, scene->materials.count) || !rgba) return 0;
    const ufbx_material *material = scene->materials.data[index];
    ufbx_vec3 color = material->fbx.diffuse_color.has_value
        ? material->fbx.diffuse_color.value_vec3 : (ufbx_vec3){ .x = 0.8, .y = 0.8, .z = 0.8 };
    ufbx_real factor = !legacy && material->fbx.diffuse_factor.has_value
        ? material->fbx.diffuse_factor.value_real : 1;
    // Unity falls back to TransparentColor.r at either factor endpoint.
    // A fully transparent fallback also denotes an unset value.
    ufbx_real transparency = material->fbx.transparency_factor.value_real;
    if (transparency == 0 || transparency == 1)
        transparency = material->fbx.transparency_color.value_vec3.x;
    ufbx_real opacity = transparency == 1 ? 1 : 1 - transparency;
    if (!legacy) {
        if (material->pbr.opacity.has_value) opacity = material->pbr.opacity.value_real;
        opacity = ufbx_find_real(&material->props, "Opacity", opacity);
    }
    rgba[0] = (float)(color.x * factor);
    rgba[1] = (float)(color.y * factor);
    rgba[2] = (float)(color.z * factor);
    rgba[3] = (float)opacity;
    // A connected emission map uses a white tint even at zero intensity.
    if (material->fbx.emission_color.texture) {
        rgba[4] = rgba[5] = rgba[6] = rgba[7] = 1;
        return !legacy && material->fbx.emission_factor.has_value &&
            material->fbx.emission_factor.value_real == 0 ? 3 : 2;
    }
    if (!legacy && material->fbx.emission_color.has_value) {
        ufbx_vec3 emission = material->fbx.emission_color.value_vec3;
        ufbx_real scale = material->fbx.emission_factor.has_value
            ? material->fbx.emission_factor.value_real : 1;
        rgba[4] = (float)(emission.x * scale);
        rgba[5] = (float)(emission.y * scale);
        rgba[6] = (float)(emission.z * scale);
        rgba[7] = (float)scale;
        return 2;
    }
    return 1;
}

UL_API int UL_CALL ul_mesh(void *handle, int index, int *info)
{
    const ufbx_mesh *mesh = get_mesh(handle, index);
    if (!mesh || !info) return 0;
    info[0] = to_int(mesh->num_indices);
    info[1] = to_int(mesh->num_triangles);
    info[2] = to_int(mesh->uv_sets.count);
    info[3] = to_int(mesh->color_sets.count);
    info[4] = to_int(mesh->skin_deformers.count);
    info[5] = to_int(mesh->blend_deformers.count);
    info[6] = mesh->generated_normals ? 2 : mesh->vertex_normal.exists;
    info[7] = mesh->vertex_tangent.exists && mesh->vertex_bitangent.exists;
    for (int i = 0; i < 6; ++i)
        if (info[i] < 0) return 0;
    return 1;
}

// Return zero only when the importer should fall back to its smoothing angle.
UL_API int UL_CALL ul_smoothing_groups(void *handle, int index, int *groups, int count)
{
    const ufbx_mesh *mesh = get_mesh(handle, index);
    if (!mesh || !groups || count < 0 || mesh->num_indices != (size_t)count) return -1;
    if (!count || (!mesh->edge_smoothing.count && !mesh->face_smoothing_mask.count &&
                   !mesh->face_smoothing.count)) return 0;
    ufbx_topo_edge *topo = calloc((size_t)count, sizeof(*topo));
    if (!topo) return -1;
    ufbx_compute_topology(mesh, topo, count);
    // Editor ByPolygon smoothing treats either nonzero face as smooth,
    // including two nonzero masks with no shared bits. Use ufbx's bool view.
    ufbx_mesh view = *mesh;
    view.face_smoothing_mask = (ufbx_uint32_list){0};
    size_t n = ufbx_generate_normal_mapping(&view, topo, count, (uint32_t*)groups, count, false);
    free(topo);
    return n && n <= (size_t)count ? 1 : -1;
}

UL_API int UL_CALL ul_corner(void *handle, int mesh_index, int index, float *data)
{
    const ufbx_mesh *mesh = get_mesh(handle, mesh_index);
    if (!mesh || !data || !valid_index(index, mesh->num_indices) ||
        !valid_index(index, mesh->vertex_indices.count) || !mesh->vertex_position.exists) return -1;
    int vertex = to_int(mesh->vertex_indices.data[index]);
    if (!valid_index(vertex, mesh->num_vertices)) return -1;

    memset(data, 0, 32 * sizeof(*data));
    write_vec3(data, ufbx_get_vertex_vec3(&mesh->vertex_position, index));
    if (mesh->vertex_normal.exists)
        write_vec3(data + 3, ufbx_get_vertex_vec3(&mesh->vertex_normal, index));
    if (mesh->vertex_tangent.exists)
        write_vec3(data + 6, ufbx_get_vertex_vec3(&mesh->vertex_tangent, index));
    if (mesh->vertex_bitangent.exists)
        write_vec3(data + 9, ufbx_get_vertex_vec3(&mesh->vertex_bitangent, index));
    if (mesh->vertex_color.exists) {
        ufbx_vec4 color = ufbx_get_vertex_vec4(&mesh->vertex_color, index);
        data[12] = (float)color.x;
        data[13] = (float)color.y;
        data[14] = (float)color.z;
        data[15] = (float)color.w;
    }
    for (size_t channel = 0; channel < mesh->uv_sets.count && channel < 8; ++channel) {
        const ufbx_vertex_vec2 *attribute = &mesh->uv_sets.data[channel].vertex_uv;
        if (!attribute->exists) continue;
        ufbx_vec2 uv = ufbx_get_vertex_vec2(attribute, index);
        data[16 + channel * 2] = (float)uv.x;
        data[17 + channel * 2] = (float)uv.y;
    }
    return vertex;
}

static double turn(ufbx_vec3 a, ufbx_vec3 b, ufbx_vec3 c, ufbx_vec3 normal)
{
    double x = b.x - a.x, y = b.y - a.y, z = b.z - a.z;
    double u = c.x - a.x, v = c.y - a.y, w = c.z - a.z;
    return (y*w - z*v)*normal.x + (z*u - x*w)*normal.y + (x*v - y*u)*normal.z;
}

// ModelImporter fixtures sweep toward smaller source X (mirrored in Unity)
// or larger Y/Z. Equal coordinates are ordered according to winding.
static int earlier(ufbx_vec3 a, ufbx_vec3 b, int axis, int reverse)
{
    int next = (axis + 1) % 3;
    if (a.v[axis] != b.v[axis]) return axis == 0 ? a.v[axis] > b.v[axis] : a.v[axis] < b.v[axis];
    return reverse ? a.v[next] < b.v[next] : a.v[next] > b.v[next];
}

typedef struct {
    const ufbx_mesh *mesh;
    ufbx_face face;
    ufbx_vec3 normal;
    int axis, reverse;
    size_t start, count;
} polygon_chain;

static uint32_t chain_index(polygon_chain chain, size_t i)
{
    return chain.face.index_begin + (uint32_t)((chain.start + i % chain.count) % chain.face.num_indices);
}

static ufbx_vec3 chain_point(polygon_chain chain, size_t i)
{
    return ufbx_get_vertex_vec3(&chain.mesh->vertex_position, chain_index(chain, i));
}

static int valid_ear(ufbx_vec3 a, ufbx_vec3 b, ufbx_vec3 c, ufbx_vec3 opposite, ufbx_vec3 normal)
{
    return turn(a, b, c, normal) > 0 &&
        (turn(a, b, opposite, normal) < 0 || turn(b, c, opposite, normal) < 0 ||
         turn(c, a, opposite, normal) < 0);
}

// Sweep both ends of the remaining chain in projected coordinate order.
// For a simple polygon the emitted triangles and remaining polygon have
// the same signed coverage as the input. Accept only if every triangle
// has positive orientation, including the last one. Otherwise discard the
// entire strip and let ufbx triangulate the original face.
static int sweep_chain(uint32_t *out, polygon_chain chain)
{
    size_t n = chain.count, lo = 0;
    ufbx_vec3 first = chain_point(chain, 0);
    for (size_t i = 1; i < n; ++i) {
        ufbx_vec3 p = chain_point(chain, i);
        if (earlier(p, first, chain.axis, chain.reverse)) {
            lo = i;
            first = p;
        }
    }
    size_t hi = lo + n - 1;
    while (hi - lo >= 2) {
        ufbx_vec3 last = chain_point(chain, hi);
        int left = earlier(first, last, chain.axis, chain.reverse);
        size_t next = left ? lo + 1 : hi - 1;
        ufbx_vec3 p = chain_point(chain, next);
        if (hi - lo > 2 && !valid_ear(last, first, p,
                chain_point(chain, left ? hi - 1 : lo + 1), chain.normal)) {
            left = !left;
            next = left ? lo + 1 : hi - 1;
            p = chain_point(chain, next);
        }
        if (!(turn(last, first, p, chain.normal) > 0)) return 0;
        *out++ = chain_index(chain, hi);
        *out++ = chain_index(chain, lo);
        *out++ = chain_index(chain, next);
        if (left) {
            ++lo;
            first = p;
        } else {
            --hi;
        }
    }
    return 1;
}

// On warped polygons a whole-face normal can select a different plane.
// Use the widest coordinate span as a baseline and maximize triangle area.
static int projection_axis(const ufbx_mesh *mesh, ufbx_face face)
{
    ufbx_vec3 low[3], high[3];
    for (uint32_t i = 0; i < face.num_indices; ++i) {
        ufbx_vec3 p = ufbx_get_vertex_vec3(&mesh->vertex_position, face.index_begin + i);
        for (int k = 0; k < 3; ++k) {
            if (!i || p.v[k] < low[k].v[k]) low[k] = p;
            if (!i || p.v[k] > high[k].v[k]) high[k] = p;
        }
    }
    int span = 0;
    for (int k = 1; k < 3; ++k)
        if (high[k].v[k] - low[k].v[k] > high[span].v[span] - low[span].v[span]) span = k;
    ufbx_vec3 a = low[span], b = high[span];
    double largest = 0;
    int dominant = 0;
    for (uint32_t i = 0; i < face.num_indices; ++i) {
        ufbx_vec3 p = ufbx_get_vertex_vec3(&mesh->vertex_position, face.index_begin + i);
        double components[3];
        double area = 0;
        for (int k = 0; k < 3; ++k) {
            int u = (k+1)%3, v = (k+2)%3;
            components[k] = (b.v[u]-a.v[u])*(p.v[v]-a.v[v]) - (b.v[v]-a.v[v])*(p.v[u]-a.v[u]);
            area += components[k] * components[k];
        }
        if (area > largest) {
            largest = area;
            dominant = 0;
            for (int k = 1; k < 3; ++k)
                if (fabs(components[k]) > fabs(components[dominant])) dominant = k;
        }
    }
    return dominant;
}

static int strip_polygon(uint32_t *out, const ufbx_mesh *mesh, ufbx_face face)
{
    if (!mesh->vertex_position.exists ||
        (size_t)face.index_begin + face.num_indices > mesh->num_indices) return 0;
    ufbx_vec3 normal = ufbx_get_weighted_face_normal(&mesh->vertex_position, face);
    int dominant = projection_axis(mesh, face);
    for (int k = 0; k < 3; ++k) if (k != dominant) normal.v[k] = 0;
    int axis = (dominant + 1) % 3;
    int reverse = (axis != 0) != (normal.v[dominant] < 0);
    size_t n = face.num_indices;
    polygon_chain whole = { mesh, face, normal, axis, reverse, 0, n };

    // A reflex corner at a local sweep extremum separates two runs.
    // Connect it to the closest event on the opposite side of the sweep.
    for (size_t i = 0; i < n; ++i) {
        ufbx_vec3 a = chain_point(whole, i + n - 1);
        ufbx_vec3 b = chain_point(whole, i);
        ufbx_vec3 c = chain_point(whole, i + 1);
        if (turn(a, b, c, normal) >= 0) continue;
        int before = earlier(a, b, axis, reverse);
        if (earlier(c, b, axis, reverse) != before) continue;
        size_t split = n;
        for (size_t j = 0; j < n; ++j) {
            ufbx_vec3 p = chain_point(whole, j);
            if (j == i || earlier(p, b, axis, reverse) == before) continue;
            if (split == n || earlier(p, chain_point(whole, split), axis, reverse) == before)
                split = j;
        }
        if (split == n) break;
        size_t distance = (split + n - i) % n;
        if (distance < 2 || distance > n - 2) break;
        polygon_chain first = whole, second = whole;
        first.start = i;
        first.count = distance + 1;
        second.start = split;
        second.count = n - distance + 1;
        if (sweep_chain(out, first) && sweep_chain(out + 3 * (distance - 1), second)) return 1;
        break;
    }
    return sweep_chain(out, whole);
}

UL_API int UL_CALL ul_mesh_triangles(void *handle, int mesh_index, int *out, uint8_t *quad_start, int triangleCapacity)
{
    const ufbx_mesh *mesh = get_mesh(handle, mesh_index);
    if (!mesh || triangleCapacity < 0 || mesh->num_triangles > (size_t)triangleCapacity ||
        mesh->num_triangles > SIZE_MAX / (4 * sizeof(*out)) || mesh->num_indices > INT_MAX) return -1;
    if (!mesh->num_triangles) return 0;
    if (!out || !quad_start || !mesh->max_face_triangles ||
        mesh->max_face_triangles > SIZE_MAX / (3 * sizeof(uint32_t))) return -1;

    size_t scratch_count = mesh->max_face_triangles * 3;
    uint32_t *scratch = malloc(scratch_count * sizeof(*scratch));
    if (!scratch) return -1;
    size_t written = 0;
    for (size_t i = 0; i < mesh->faces.count; ++i) {
        ufbx_face face = mesh->faces.data[i];
        if (face.num_indices < 3) continue;
        int slot = i < mesh->face_material.count ? to_int(mesh->face_material.data[i]) : 0;
        size_t count;
        if (face.num_indices == 4) {
            // The default ModelImporter splits across polygon corners 0 and 2,
            // even when the other diagonal is shorter. Keep per-corner attributes.
            uint32_t base = face.index_begin;
            if (scratch_count < 6 || (size_t)base + 4 > mesh->num_indices) {
                free(scratch);
                return -1;
            }
            scratch[0] = base;
            scratch[1] = base + 2;
            scratch[2] = base + 3;
            scratch[3] = base;
            scratch[4] = base + 1;
            scratch[5] = base + 2;
            count = 2;
        } else if (face.num_indices > 4 && face.num_indices - 2 <= mesh->max_face_triangles &&
                   strip_polygon(scratch, mesh, face)) {
            count = face.num_indices - 2;
        } else {
            count = ufbx_triangulate_face(scratch, scratch_count, mesh, face);
        }
        if (slot < 0 || count != face.num_indices - 2 || count > mesh->num_triangles - written) {
            free(scratch);
            return -1;
        }
        for (size_t j = 0; j < count; ++j) {
            int *triangle = out + written * 4;
            quad_start[written] = face.num_indices == 4 && j == 0;
            triangle[0] = slot;
            triangle[1] = (int)scratch[j * 3];
            triangle[2] = (int)scratch[j * 3 + 1];
            triangle[3] = (int)scratch[j * 3 + 2];
            ++written;
        }
    }
    free(scratch);
    return written == mesh->num_triangles ? (int)written : -1;
}

UL_API const char *UL_CALL ul_material_name(void *handle, int index)
{
    const ufbx_scene *scene = handle;
    if (!scene || !valid_index(index, scene->materials.count)) return NULL;
    return scene->materials.data[index]->name.data;
}

UL_API int UL_CALL ul_texture_count(void *handle, int material)
{
    const ufbx_scene *s = handle;
    if (!s || !valid_index(material, s->materials.count)) return -1;
    return to_int(s->materials.data[material]->textures.count);
}

// Borrowed strings stay valid until ul_free. Never resolve or open an FBX path.
UL_API int UL_CALL ul_texture_transforms(void *handle, int material, int slot,
    const char **property, const char **file, const char **uv, int *flags, float *matrix)
{
    const ufbx_scene *s = handle;
    if (!s || !valid_index(material, s->materials.count) ||
        !property || !file || !uv || !flags || !matrix) return -1;
    ufbx_material_texture_list list = s->materials.data[material]->textures;
    if (!valid_index(slot, list.count)) return -1;
    const ufbx_material_texture *link = &list.data[slot];
    const ufbx_texture *t = link->texture;
    if (!t || t->type != UFBX_TEXTURE_FILE) return -1;
    *property = link->material_prop.data;
    *file = t->relative_filename.length ? t->relative_filename.data : t->absolute_filename.data;
    *uv = t->uv_set.data;
    *flags = (t->wrap_u == UFBX_WRAP_CLAMP ? 1 : 0) |
             (t->wrap_v == UFBX_WRAP_CLAMP ? 2 : 0) |
             (t->content.size ? 4 : 0);
    const ufbx_matrix *m = &t->uv_to_texture;
    matrix[0] = (float)m->m00;
    matrix[1] = (float)m->m10;
    matrix[2] = (float)m->m01;
    matrix[3] = (float)m->m11;
    matrix[4] = (float)m->m03;
    matrix[5] = (float)m->m13;
    // Standard uses the FBX property values directly, before pivots and rotation.
    ufbx_vec3 scale = ufbx_find_vec3(&t->props, "Scaling", (ufbx_vec3){ .x=1, .y=1, .z=1 });
    ufbx_vec3 offset = ufbx_find_vec3(&t->props, "Translation", ufbx_zero_vec3);
    matrix[6] = (float)scale.x;
    matrix[7] = (float)scale.y;
    matrix[8] = (float)offset.x;
    matrix[9] = (float)offset.y;
    return to_int(t->typed_id);
}

// Returns zero for a node without a light. Positive values encode FBX LightType + 1.
UL_API int UL_CALL ul_light(void *handle, int index, float *values)
{
    const ufbx_node *node = get_node(handle, index);
    if (!node) return -1;
    const ufbx_light *light = node->light;
    if (!light) return 0;
    // Without a default attribute Unity keeps the transform only.
    if (ufbx_find_int(&node->props, "DefaultAttributeIndex", -1) < 0) return 0;
    write_vec3(values, light->color);
    values[3] = (float)light->intensity;
    values[4] = (float)ufbx_find_real(&light->props, "FarAttenuationEnd", -1);
    values[5] = (float)ufbx_find_real(&light->props, "OuterAngle", 45);
    values[6] = ufbx_find_bool(&light->props, "CastShadows", false);
    return (int)light->type + 1;
}

// Keep the original film gate and offsets. The projection depends on importer settings.
UL_API int UL_CALL ul_camera(void *handle, int index, float *values)
{
    const ufbx_node *node = get_node(handle, index);
    if (!node) return -1;
    if (!node->camera || ufbx_find_int(&node->props, "DefaultAttributeIndex", -1) < 0) return 0;
    const ufbx_props *p = &node->camera->props;
    values[0] = (float)ufbx_find_real(p, "NearPlane", 10);
    values[1] = (float)ufbx_find_real(p, "FarPlane", 4000);
    values[2] = (float)ufbx_find_real(p, "FilmWidth", 0.816);
    values[3] = (float)ufbx_find_real(p, "FilmHeight", 0.612);
    values[4] = (float)ufbx_find_real(p, "FilmOffsetX", 0);
    values[5] = (float)ufbx_find_real(p, "FilmOffsetY", 0);
    values[6] = (float)ufbx_find_real(p, "FocalLength", 34.89328);
    values[7] = (float)ufbx_find_real(p, "FieldOfView", 33.330788);
    values[8] = (float)ufbx_find_real(p, "FocusDistance", 200);
    values[9] = (float)ufbx_find_int(p, "GateFit", 0);
    values[10] = (float)ufbx_find_int(p, "ApertureMode", 3);
    values[11] = (float)ufbx_find_int(p, "CameraProjectionType", 0);
    values[12] = ufbx_find_prop(p, "ApertureMode") != NULL;
    ufbx_vec3 eye = ufbx_find_vec3(p, "Position", ufbx_zero_vec3);
    ufbx_vec3 target = ufbx_find_vec3(p, "InterestPosition", ufbx_zero_vec3);
    double x = eye.x - target.x, y = eye.y - target.y, z = eye.z - target.z;
    values[13] = (float)sqrt(x*x + y*y + z*z);
    return 1;
}
