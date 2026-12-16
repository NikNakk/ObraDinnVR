using UnityEngine;

namespace DinnVR
{
    public sealed partial class Driver
    {
        static bool worldDots = true;
        static readonly int dotRay = Shader.PropertyToID("_DinnRay");
        static readonly int dotAcross = Shader.PropertyToID("_DinnAcross");
        static readonly int dotUp = Shader.PropertyToID("_DinnUp");
        static readonly int dotEye = Shader.PropertyToID("_DinnEye");
        const float SkySamples = 560f; // per radian
        const float SurfaceSamples = 260f; // per game metre

        static void ToggleDots()
        {
            worldDots = !worldDots;
            Log("World dither " + (worldDots ? "on" : "off"));
        }

        static Vector4 DotVector(Vector3 v, float w)
        {
            return new Vector4(v.x,v.y,v.z,w);
        }

        static void SetDots(OneBit one, Camera camera)
        {
            if (!worldDots)
            {
                Shader.SetGlobalVector(dotRay,Vector4.zero);
                return;
            }
            // OneBit's primary geometry layer uses a 50 m far plane. Its
            // reversed D3D11 depth is still bound during the lined resolve.
            var tr = camera.transform;
            // The input UV of Unity's image-effect blit starts at the lower left.
            var t = tangents;
            float tile = one.assets.ditherTexture.width;
            const float farInv = 1f/50f;
            Shader.SetGlobalVector(dotRay,DotVector(tr.rotation * new Vector3(t.x,t.z,1f),SkySamples/tile));
            Shader.SetGlobalVector(dotAcross,DotVector(tr.right * (t.y-t.x),1f/camera.nearClipPlane-farInv));
            Shader.SetGlobalVector(dotUp,DotVector(tr.up * (t.w-t.z),farInv));
            Shader.SetGlobalVector(dotEye,DotVector(tr.position,SurfaceSamples/tile));
        }
    }
}
