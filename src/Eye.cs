using System;
using UnityEngine;

namespace DinnVR
{
    internal static class Geometry
    {
        internal static Matrix4x4 Frustum(Vector4 t, float near, float far)
        {
            // Tangents are signed left, right, bottom, top. Unity camera space looks down -Z.
            float w = t.y - t.x, h = t.w - t.z, d = far - near;
            return new Matrix4x4
            {
                m00 = 2f / w, m02 = (t.y + t.x) / w,
                m11 = 2f / h, m12 = (t.w + t.z) / h,
                m22 = -(far + near) / d, m23 = -2f * near * far / d, m32 = -1f
            };
        }

        internal static Quaternion Yaw(Quaternion rotation)
        {
            var forward = rotation * Vector3.forward;
            return Quaternion.AngleAxis(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, Vector3.up);
        }

        internal static void Check(EyeData eye)
        {
            var t = eye.Tangents;
            if (!(t.x < 0 && t.y > 0 && t.z < 0 && t.w > 0))
                throw new InvalidOperationException("Invalid OpenXR view angles");
            var p = Frustum(t, 0.05f, 50f);
            var lo = p.MultiplyPoint(new Vector3(t.x, t.z, -1f));
            var hi = p.MultiplyPoint(new Vector3(t.y, t.w, -1f));
            if (Mathf.Abs(lo.x+1f)+Mathf.Abs(lo.y+1f)+Mathf.Abs(hi.x-1f)+Mathf.Abs(hi.y-1f)>0.0001f)
                throw new InvalidOperationException("OpenXR frustum projection failed");
        }
    }

    internal sealed class Image
    {
        internal RenderTexture Texture;
        internal IntPtr Pointer;
        internal void Ensure(int width, int height)
        {
            if (Texture && Texture.IsCreated() && Texture.width == width && Texture.height == height) return;
            if (Texture) UnityEngine.Object.Destroy(Texture);
            Texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "DinnVR output", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            if (!Texture.Create()) throw new InvalidOperationException("Could not allocate VR target");
            Pointer = Texture.GetNativeTexturePtr();
            if (Pointer == IntPtr.Zero) throw new InvalidOperationException("Invalid D3D11 texture");
        }

        static readonly bool flipY = Environment.GetEnvironmentVariable("DINNVR_FLIP_Y") != "0";

        internal void CopyFlipped(RenderTexture source)
        {
            Ensure(source.width, source.height);
            if (flipY) Graphics.Blit(source, Texture, new Vector2(1f, -1f), new Vector2(0f, 1f));
            else Graphics.Blit(source, Texture);
        }

        internal void Capture(string name)
        {
            var saved = RenderTexture.active;
            var cpu = new Texture2D(Texture.width, Texture.height, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = Texture;
                cpu.ReadPixels(new Rect(0,0,Texture.width,Texture.height), 0,0, false);
                cpu.Apply(false);
                System.IO.File.WriteAllBytes(name, cpu.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = saved;
                UnityEngine.Object.Destroy(cpu);
            }
        }
    }
}
