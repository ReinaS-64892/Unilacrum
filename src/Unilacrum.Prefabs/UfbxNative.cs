// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using System.Runtime.InteropServices;

namespace Unilacrum.Prefabs;

internal static class UfbxNative
{
    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_mikk_faces(int vertices, int count, int[] indices, int faces, int[] starts,
        Vector3[] positions,
        Vector3[] normals, Vector2[] uv, [Out] Vector4[] output);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_texture_count(IntPtr scene, int material);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_texture_transforms(IntPtr scene, int material, int slot,
        out IntPtr property, out IntPtr file, out IntPtr uv, out int flags, [Out] float[] matrix);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr ul_material_name(IntPtr scene, int index);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr ul_load_obj(byte[] bytes, nuint length, [Out] byte[] error, nuint errorCapacity);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr ul_load_custom(byte[] bytes, nuint length, [Out] byte[] error, nuint errorCapacity);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr ul_load(byte[] bytes, nuint length, [Out] byte[] error, nuint errorCapacity);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void ul_free(IntPtr scene);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_count(IntPtr scene, int kind);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern double ul_setting(IntPtr scene, int kind);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_skeleton_order(IntPtr scene, int count, [Out] int[] order);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_sibling_order(IntPtr scene, int count, [Out] int[] order);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr ul_node(IntPtr scene, int index, [Out] int[] info, [Out] float[] trs);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void ul_prepare_animation(IntPtr scene);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_visible(IntPtr scene, int index, int parentVisible);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_light(IntPtr scene, int index, [Out] float[] values);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_transform_constraint(IntPtr scene, int index, [Out] int[] info, [Out] float[] values);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_transform_source(IntPtr scene, int index, int source, [Out] float[] values);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_camera_target(IntPtr scene, int index, out int up, out float roll);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_camera(IntPtr scene, int index, [Out] float[] values);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_material_layer(IntPtr scene, int mesh);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_slot(IntPtr scene, int index, int slot);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_material_surface(IntPtr scene, int index, out float value, out float bump);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_material_colors(IntPtr scene, int index, int legacy, [Out] float[] rgba);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_mesh(IntPtr scene, int index, [Out] int[] info);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_smoothing_groups(IntPtr scene, int meshIndex, [Out] int[] groups, int count);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_shape_smoothing_groups(IntPtr scene, int meshIndex, [Out] int[] groups, int count);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_corner(IntPtr scene, int meshIndex, int index, [Out] float[] data);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_mesh_triangles(IntPtr scene, int meshIndex, [Out] int[] output,
        [Out] byte[] quadStart, int triangleCapacity);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_bones(IntPtr scene, int mesh);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_bone(IntPtr scene, int mesh, int bone, [Out] float[] matrix);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_weights(IntPtr scene, int mesh, int vertex, int capacity,
        [Out] int[]? bones, [Out] float[]? weights);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_same_shapes(IntPtr scene, int mesh, int a, int b, int normals);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_same_shape_positions(IntPtr scene, int mesh, int a, int b);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_shapes(IntPtr scene, int mesh, int deformer);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr ul_shape(IntPtr scene, int mesh, int deformer, int shape,
        out int frames, out float weight);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_shape_property(IntPtr scene, int mesh, int node, int deformer, int shape,
        out float weight);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_frame_normals(IntPtr scene, int mesh, int deformer, int shape, int frame,
        int count, int[] vertices, [Out] float[] xyz);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_frame(IntPtr scene, int mesh, int deformer, int shape, int frame,
        out float weight, int count, int[] vertices, [Out] float[] xyz);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr ul_clip(IntPtr scene, int clip, [Out] double[] info);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr ul_next_custom(IntPtr scene, int clip, int node, ref int cursor);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_material_keys(IntPtr scene, int clip, int index, int field);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_sample_material(IntPtr scene, int clip, int index, int field, int axis,
        double time, [Out] float[]? output);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_sample_custom(IntPtr scene, int clip, int node, int index, double time, [Out] float[]? output);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_sample_constraint(IntPtr scene, int clip, int index, int source, int channel,
        double time, [Out] float[]? output);

    [DllImport("unilacrum_ufbx", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int ul_sample_v4(IntPtr scene, int clip, int target, int deformer, int channel,
        double time, [Out] float[]? output);
}
