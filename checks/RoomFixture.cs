// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.Linq;
using System.IO;
using UnityEngine;

public static class RoomFixture
{
    public static void Check(GameObject root)
    {
        if (!root || root.name != "Room" || root.transform.childCount != 3)
            throw new InvalidDataException("Unexpected Room hierarchy.");
        var lamp = root.transform.GetChild(0);
        var left = root.transform.GetChild(1);
        var right = root.transform.GetChild(2);
        if (lamp.name != "Lamp" || lamp.localPosition != new Vector3(1, 2, 0) ||
            left.name != "Tetrahedron" || right.name != "Tetrahedron" ||
            left.localPosition != Vector3.left * 1.5f || right.localPosition != Vector3.right * 1.5f)
            throw new InvalidDataException("Child order or local transforms changed.");
        var mesh = left.GetComponent<MeshFilter>().sharedMesh;
        var material = left.GetComponent<MeshRenderer>().sharedMaterial;
        if (!mesh || mesh != right.GetComponent<MeshFilter>().sharedMesh ||
            !mesh.vertices.SequenceEqual(new[] { Vector3.up, new Vector3(-1,-1,-1), new Vector3(1,-1,-1), new Vector3(0,-1,1) }) ||
            !mesh.triangles.SequenceEqual(new[] { 0,2,1, 0,3,2, 0,1,3, 1,2,3 }) ||
            mesh.bounds.size != Vector3.one * 2)
            throw new InvalidDataException("Unexpected mesh or shared reference.");
        if (!material || material != right.GetComponent<MeshRenderer>().sharedMaterial ||
            material.shader.name != "Unlit/Color")
            throw new InvalidDataException("Unexpected shader or shared material.");
        if (SavedColor(material) != new Color(1, .25f, .125f, 1))
            throw new InvalidDataException("Unexpected color.");
    }

    public static Color SavedColor(Material material)
    {
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null &&
            !material.HasProperty("_Color"))
        {
            // In -nographics a bundled shader may expose no properties. Inspect
            // the saved color on a copy using the Editor's built-in shader.
            var copy = new Material(material);
            try
            {
                copy.shader = Shader.Find(material.shader.name);
                return copy.color;
            }
            finally { Object.DestroyImmediate(copy); }
        }
        return material.color;
    }
}
