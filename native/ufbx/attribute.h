// SPDX-License-Identifier: AGPL-3.0-or-later
#ifndef UL_ATTRIBUTE_H
#define UL_ATTRIBUTE_H

#include "ufbx.h"

// Camera and light share one default attribute index, including mesh slots.
// A default camera or light can coexist with a mesh.
static const ufbx_element *ul_default_attribute(const ufbx_node *node, ufbx_element_type type)
{
    int64_t index = ufbx_find_int(&node->props, "DefaultAttributeIndex", -1);
    if (index < 0 || (uint64_t)index >= node->all_attribs.count) return NULL;
    const ufbx_element *attribute = node->all_attribs.data[index];
    return attribute->type == type ? attribute : NULL;
}

// A selected mesh wins. Otherwise Unity renders the first mesh connection,
// whereas node->mesh points to the last connected mesh.
static const ufbx_mesh *ul_render_mesh(const ufbx_node *node)
{
    if (!node->mesh || node->all_attribs.count == 1) return node->mesh;
    const ufbx_element *selected = ul_default_attribute(node, UFBX_ELEMENT_MESH);
    if (selected) return ufbx_as_mesh(selected);
    for (size_t i = 0; i < node->all_attribs.count; ++i) {
        const ufbx_mesh *mesh = ufbx_as_mesh(node->all_attribs.data[i]);
        if (mesh) return mesh;
    }
    return NULL;
}

#endif
