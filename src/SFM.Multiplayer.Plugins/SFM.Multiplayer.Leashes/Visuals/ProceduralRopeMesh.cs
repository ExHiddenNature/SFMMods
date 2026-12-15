using System;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Visuals
{
    internal sealed class ProceduralRopeMesh : IDisposable
    {
        private const int Segments = 12;
        private const int RadialSides = 6;
        private const int RingCount = Segments + 1;

        private readonly GameObject _gameObject;
        private readonly MeshFilter _meshFilter;
        private readonly MeshRenderer _meshRenderer;
        private readonly Mesh _mesh;
        private readonly Vector3[] _centerPoints = new Vector3[RingCount];
        private readonly Vector3[] _vertices = new Vector3[RingCount * RadialSides];
        private readonly Vector3[] _normals = new Vector3[RingCount * RadialSides];
        private readonly int[] _triangles = new int[Segments * RadialSides * 6];
        private Material? _material;
        private Color _lastColor;
        private bool _hasColor;
        private bool _disposed;

        public ProceduralRopeMesh(string name)
        {
            _gameObject = new GameObject(name);
            _meshFilter = _gameObject.AddComponent<MeshFilter>();
            _meshRenderer = _gameObject.AddComponent<MeshRenderer>();

            _mesh = new Mesh
            {
                name = name + "_Mesh"
            };
            _mesh.MarkDynamic();

            BuildTriangles();
            _mesh.vertices = _vertices;
            _mesh.normals = _normals;
            _mesh.triangles = _triangles;
            _meshFilter.sharedMesh = _mesh;

            _meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _meshRenderer.receiveShadows = false;

            _material = CreateRopeMaterial();
            if (_material != null)
                _meshRenderer.sharedMaterial = _material;
        }

        public void SetActive(bool active)
        {
            if (!_disposed && _gameObject != null && _gameObject.activeSelf != active)
                _gameObject.SetActive(active);
        }

        public void UpdateGeometry(
            Vector3 startWorld,
            Vector3 endWorld,
            float radius,
            float maxLength,
            float maxSag,
            Color color)
        {
            if (_disposed || _gameObject == null)
                return;

            Vector3 delta = endWorld - startWorld;
            float dist = delta.magnitude;
            if (dist < 0.002f)
            {
                SetActive(false);
                return;
            }

            SetActive(true);
            ApplyColor(color);

            float slack = Mathf.Max(0f, maxLength - dist);
            float sag = maxSag > 0.001f ? Mathf.Min(maxSag, slack * 0.65f) : 0f;

            for (int i = 0; i < RingCount; i++)
            {
                float t = i / (float)Segments;
                Vector3 p = Vector3.Lerp(startWorld, endWorld, t);
                if (sag > 0.0005f)
                    p.y -= 4f * t * (1f - t) * sag;
                _centerPoints[i] = p;
            }

            Vector3 firstTangent = (_centerPoints[1] - _centerPoints[0]).normalized;
            if (firstTangent.sqrMagnitude < 0.0001f)
                firstTangent = delta.normalized;

            Vector3 refAxis = Mathf.Abs(firstTangent.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 side = Vector3.Cross(firstTangent, refAxis).normalized;

            float safeRadius = Mathf.Clamp(radius, 0.002f, 0.1f);

            for (int i = 0; i < RingCount; i++)
            {
                Vector3 tangent;
                if (i == 0)
                    tangent = _centerPoints[1] - _centerPoints[0];
                else if (i == Segments)
                    tangent = _centerPoints[Segments] - _centerPoints[Segments - 1];
                else
                    tangent = _centerPoints[i + 1] - _centerPoints[i - 1];

                if (tangent.sqrMagnitude < 0.000001f)
                    tangent = firstTangent;
                else
                    tangent.Normalize();

                side -= tangent * Vector3.Dot(side, tangent);
                if (side.sqrMagnitude < 0.0001f)
                {
                    Vector3 fallbackRef = Mathf.Abs(tangent.y) < 0.9f ? Vector3.up : Vector3.right;
                    side = Vector3.Cross(tangent, fallbackRef);
                }
                side.Normalize();

                // Ensure right/up/tangent form a consistent left-handed basis: Cross(u, v) == tangent.
                Vector3 binormal = Vector3.Cross(tangent, side).normalized;
                Vector3 center = _centerPoints[i];
                int ringOffset = i * RadialSides;

                for (int j = 0; j < RadialSides; j++)
                {
                    float angle = (j / (float)RadialSides) * (Mathf.PI * 2f);
                    float cos = Mathf.Cos(angle);
                    float sin = Mathf.Sin(angle);
                    Vector3 normal = side * cos + binormal * sin;
                    _normals[ringOffset + j] = normal;
                    _vertices[ringOffset + j] = center + normal * safeRadius;
                }
            }

            _mesh.vertices = _vertices;
            _mesh.normals = _normals;
            _mesh.RecalculateBounds();
        }

        private void BuildTriangles()
        {
            int idx = 0;
            for (int i = 0; i < Segments; i++)
            {
                int rowA = i * RadialSides;
                int rowB = (i + 1) * RadialSides;

                for (int j = 0; j < RadialSides; j++)
                {
                    int jNext = (j + 1) % RadialSides;

                    int v00 = rowA + j;
                    int v01 = rowA + jNext;
                    int v10 = rowB + j;
                    int v11 = rowB + jNext;

                    _triangles[idx++] = v00;
                    _triangles[idx++] = v01;
                    _triangles[idx++] = v10;

                    _triangles[idx++] = v01;
                    _triangles[idx++] = v11;
                    _triangles[idx++] = v10;
                }
            }
        }

        private void ApplyColor(Color color)
        {
            if (_material == null)
                return;

            if (_hasColor && _lastColor == color)
                return;

            _lastColor = color;
            _hasColor = true;
            _material.color = color;
            if (_material.HasProperty("_BaseColor"))
                _material.SetColor("_BaseColor", color);
        }

        private static Material? CreateRopeMaterial()
        {
            Shader? shader = Shader.Find("Standard")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Color");

            if (shader != null)
                return new Material(shader);

            var primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                var renderer = primitive.GetComponent<MeshRenderer>();
                if (renderer != null && renderer.sharedMaterial != null)
                    return new Material(renderer.sharedMaterial);
            }
            finally
            {
                UnityEngine.Object.Destroy(primitive);
            }

            return null;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            if (_mesh != null)
                UnityEngine.Object.Destroy(_mesh);
            if (_material != null)
                UnityEngine.Object.Destroy(_material);
            if (_gameObject != null)
                UnityEngine.Object.Destroy(_gameObject);
        }
    }
}
