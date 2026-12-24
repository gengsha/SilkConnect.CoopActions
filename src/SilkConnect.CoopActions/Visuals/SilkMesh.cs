// Procedural dynamic mesh renderer for silk strands, arcs, glows, and glints (zero per-frame Mesh/Material allocs).
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/SilkMesh.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilkConnect.CoopActions.Visuals;

internal abstract class SilkMesh
{
    protected static readonly Color White = new(1f, 0.995f, 0.963f);
    protected static readonly Color Silver = new(0.71f, 0.91f, 1f);
    protected static readonly Color Gold = new(1f, 0.753f, 0.373f);
    protected static readonly Color Pearl = new(1f, 0.9f, 0.71f);

    private const int MaxPoints = 81;
    protected readonly Vector3[] Path = new Vector3[MaxPoints];
    private readonly List<Vector3> vertices = new(1536);
    private readonly List<Color32> colors = new(1536);
    private readonly List<int> indices = new(4608);
    private static readonly Vector2[] Ring = MakeRing();
    private static readonly float[]?[] Tapers = new float[MaxPoints + 1][];

    private readonly string meshName;
    private readonly int sortingOrder;
    private GameObject? root;
    private Mesh? mesh;
    private Material? material;

    protected SilkMesh(string name, int order)
    {
        meshName = name;
        sortingOrder = order;
    }

    private static Vector2[] MakeRing()
    {
        var circle = new Vector2[48];
        for (int i = 0; i < circle.Length; i++)
        {
            float angle = 2f * Mathf.PI * i / circle.Length;
            circle[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        }
        return circle;
    }

    protected bool Begin(Vector3 centre, bool mirror = false)
    {
        if (root == null)
        {
            DisposeMesh();
            var shader = Shader.Find("Sprites/Default");
            if (shader == null) return false;
            root = new GameObject(meshName);
            material = new Material(shader);
            mesh = new Mesh { name = meshName };
            mesh.MarkDynamic();
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.sortingOrder = sortingOrder;
        }
        root.transform.position = centre;
        if (mirror || root.transform.localScale.x < 0f)
            root.transform.localScale = mirror ? new Vector3(-1f, 1f, 1f) : Vector3.one;

        vertices.Clear();
        colors.Clear();
        indices.Clear();
        return true;
    }

    protected void Finish()
    {
        if (mesh == null) return;
        mesh.Clear();
        if (vertices.Count == 0) return;
        mesh.SetVertices(vertices);
        mesh.SetColors(colors);
        mesh.SetTriangles(indices, 0);
    }

    private void Vertex(Vector3 position, Color32 color)
    {
        vertices.Add(position);
        colors.Add(color);
    }

    protected void Triangle(Vector2 a, Vector2 b, Vector2 c, Color color) =>
        Triangle(a, b, c, color, color, color);

    protected void Triangle(Vector2 a, Vector2 b, Vector2 c, Color first, Color second, Color third)
    {
        int idx = vertices.Count;
        Vertex(a, first);
        Vertex(b, second);
        Vertex(c, third);
        indices.Add(idx);
        indices.Add(idx + 1);
        indices.Add(idx + 2);
    }

    protected void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color left, Color right)
    {
        Vertex(a, left);
        Vertex(d, right);
        Vertex(b, left);
        Vertex(c, right);
        Join(vertices.Count - 2);
    }

    private void Join(int index)
    {
        indices.Add(index - 2);
        indices.Add(index - 1);
        indices.Add(index);
        indices.Add(index);
        indices.Add(index - 1);
        indices.Add(index + 1);
    }

    private static float[] MakeTaper(int count)
    {
        var scales = new float[count];
        for (int i = 1; i < count - 1; i++)
            scales[i] = Mathf.Pow(Mathf.Sin(Mathf.PI * i / (count - 1)), 0.62f);
        return scales;
    }

    protected void Stroke(int count, float width, Color color, float alpha = 1f, float taper = 0f)
    {
        if (count < 2 || count > MaxPoints || alpha <= 0.001f || width < 0.0005f) return;
        color.a *= alpha;
        Color32 tint = color;
        var scales = taper > 0f ? Tapers[count] ??= MakeTaper(count) : null;
        for (int i = 0; i < count; i++)
        {
            var delta = Path[i + 1 == count ? i : i + 1] - Path[i == 0 ? 0 : i - 1];
            float scale = scales == null ? 1f : Mathf.Lerp(1f, scales[i], taper);
            var normal = new Vector3(-delta.y, delta.x).normalized * (width * 0.5f * scale);
            int idx = vertices.Count;
            Vertex(Path[i] - normal, tint);
            Vertex(Path[i] + normal, tint);
            if (i != 0) Join(idx);
        }
    }

    protected void Thread(int count, float width, Color color, float alpha, float taper = 1f)
    {
        Stroke(count, width * 3.7f, color, 0.19f * alpha, taper);
        Stroke(count, width, color, alpha, taper);
    }

    protected void GridVertex(Vector3 point, Color32 color, int row, int column, int columns)
    {
        int index = vertices.Count;
        Vertex(point, color);
        if (row == 0 || column == 0) return;
        int prev = index - columns;
        indices.Add(prev - 1);
        indices.Add(prev);
        indices.Add(index);
        indices.Add(prev - 1);
        indices.Add(index);
        indices.Add(index - 1);
    }

    internal void Hide()
    {
        if (mesh != null) mesh.Clear();
    }

    protected void Glow(Vector3 centre, Vector3 axis, Vector3 normal, float radiusX, float radiusY, Color color, float alpha)
    {
        if (alpha <= 0.001f || radiusX <= 0.0005f || radiusY <= 0.0005f) return;
        Color centerColor = color;
        centerColor.a *= alpha;
        Color edgeColor = color;
        edgeColor.a = 0f;
        Color32 c0 = centerColor;
        Color32 c1 = edgeColor;

        int centerIdx = vertices.Count;
        Vertex(centre, c0);
        for (int i = 0; i < Ring.Length; i++)
        {
            var pt = centre + axis * (Ring[i].x * radiusX) + normal * (Ring[i].y * radiusY);
            Vertex(pt, c1);
        }
        for (int i = 0; i < Ring.Length; i++)
        {
            int next = (i + 1) % Ring.Length;
            indices.Add(centerIdx);
            indices.Add(centerIdx + 1 + i);
            indices.Add(centerIdx + 1 + next);
        }
    }

    protected void Glint(Vector3 centre, Vector3 axis, Vector3 normal, float size, Color color, float alpha)
    {
        if (alpha <= 0.001f || size <= 0.0005f) return;
        Color inner = color;
        inner.a *= alpha;
        Color outer = color;
        outer.a = 0f;

        float thin = size * 0.18f;
        Triangle(centre, centre + axis * size, centre + normal * thin, inner, outer, outer);
        Triangle(centre, centre + normal * thin, centre - axis * size, inner, outer, outer);
        Triangle(centre, centre - axis * size, centre - normal * thin, inner, outer, outer);
        Triangle(centre, centre - normal * thin, centre + axis * size, inner, outer, outer);

        Triangle(centre, centre + normal * (size * 0.72f), centre + axis * thin, inner, outer, outer);
        Triangle(centre, centre + axis * thin, centre - normal * (size * 0.72f), inner, outer, outer);
        Triangle(centre, centre - normal * (size * 0.72f), centre - axis * thin, inner, outer, outer);
        Triangle(centre, centre - axis * thin, centre + normal * (size * 0.72f), inner, outer, outer);
    }

    protected void DisposeMesh()
    {
        if (root != null) Object.Destroy(root);
        if (mesh != null) Object.Destroy(mesh);
        if (material != null) Object.Destroy(material);
        root = null;
        mesh = null;
        material = null;
    }
}
