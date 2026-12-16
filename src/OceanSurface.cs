using System;
using System.Collections.Generic;
using UnityEngine;

namespace DinnVR
{
    public sealed partial class Driver
    {
        static OceanSurface sea;
        static OceanSurface skyForEye;
        static bool isLeftPass;
        static int waterPasses;

        // A four-vertex plane in the game's scaled sky layer carries the animated
        // highlight. Compute coordinates at the actual sky camera position. The
        // mask is a function of world bearing, independent of screen X and roll.
        sealed class OceanSurface
        {
            readonly MeshFilter filter;
            readonly Mesh original, l, r;
            readonly Vector3[] vertices;
            readonly Vector2[] tex;
            readonly List<Vector4> coords = new List<Vector4>(4);
            readonly int mask;
            readonly Transform plane;
            readonly Material water;
            readonly Sky sky;

            internal OceanSurface(Sky owner, Material mat)
            {
                sky = owner;
                water = mat;
                foreach(var renderer in owner.GetComponentsInChildren<MeshRenderer>())
                {
                    if (renderer.sharedMaterial != mat || mat.shader.name != "OneBit/OceanMoon") continue;
                    filter = renderer.GetComponent<MeshFilter>();
                    if (!filter) break;
                    original = filter.sharedMesh;
                    if (!original || !original.isReadable || original.vertexCount != 4) break;
                    vertices = original.vertices;
                    tex = original.uv;
                    if (tex.Length != vertices.Length) break;
                    plane = filter.transform;
                    mask = 1 << renderer.gameObject.layer;
                    l = Clone(original);
                    r = Clone(original);
                    Log("OceanMoon world mask ready layer=" + renderer.gameObject.layer);
                    break;
                }
            }

            static Mesh Clone(Mesh mesh)
            {
                var copy = UnityEngine.Object.Instantiate(mesh);
                copy.hideFlags = HideFlags.HideAndDontSave;
                copy.MarkDynamic();
                return copy;
            }

            internal void Release()
            {
                if (l) UnityEngine.Object.Destroy(l);
                if (r) UnityEngine.Object.Destroy(r);
            }

            internal bool Valid { get { return filter && l && r; } }
            internal bool Applies(Camera cam) { return cam.cullingMask == mask; }

            internal void Render(Camera cam)
            {
                var center = cam.transform.position;
                var forward = Vector3.ProjectOnPlane(-sky.transform.right,Vector3.up).normalized;
                var lateral = Vector3.Cross(Vector3.up,forward);
                var localToWorld = plane.localToWorldMatrix;
                coords.Clear();
                for(int i=0;i<vertices.Length;i++)
                {
                    var ray = localToWorld.MultiplyPoint3x4(vertices[i]) - center;
                    float distance = Vector3.Dot(ray,forward);
                    if (distance <= .5f) { cam.Render(); return; }
                    coords.Add(new Vector4(tex[i].x,tex[i].y,Vector3.Dot(ray,lateral),-distance));
                }
                Mesh eyeMesh = isLeftPass ? l : r;
                eyeMesh.SetUVs(0,coords);
                try
                {
                    filter.sharedMesh = eyeMesh;
                    water.SetFloat(moonProperty,0f);
                    cam.Render();
                    ++waterPasses;
                }
                finally
                {
                    water.SetFloat(moonProperty,desktopMoon);
                    filter.sharedMesh = original;
                }
            }
        }
    }
}
