using UnityEngine;

namespace DinnVR
{
    public sealed partial class Driver
    {
        // HelpIris owns this dedicated overlay camera. Its logical 16:9 canvas
        // is the same in both eyes, but the per-eye viewport coordinates are not.
        const float PromptDepth = 1.65f;
        // Full canvas height in tangent space. The actual controls are at the bottom.
        const float PromptHeight = 1f;

        static bool ProjectPrompt(OneBit.LinedSettings settings)
        {
            return correctEffects && settings.preOverlayCamera && !settings.nether && settings.soloLayerBits == 0;
        }

        static Vector4 ClipColumn(Vector3 v, Vector4 fov)
        {
            return new Vector4((2f*v.x-(fov.x+fov.y)*v.z)/(fov.y-fov.x),
                               (2f*v.y-(fov.z+fov.w)*v.z)/(fov.w-fov.z),
                               0f, v.z);
        }

        static Matrix4x4 PromptProjection(EyeData eye)
        {
            var head = Quaternion.Slerp(frame.Left.Rotation,frame.Right.Rotation,.5f);
            var center = (frame.Left.Position + frame.Right.Position) * .5f;
            var inv = Quaternion.Inverse(eye.Rotation);
            var basis = inv * head;
            var origin = inv * (center - eye.Position) / PromptDepth + basis * Vector3.forward;
            var fov = eye.Tangents;
            float halfHeight = .5f * PromptHeight;
            var warp = new Matrix4x4();
            warp.SetColumn(0,ClipColumn(basis * Vector3.right * (halfHeight * 16f / 9f),fov));
            warp.SetColumn(1,ClipColumn(basis * Vector3.up * halfHeight,fov));
            warp.SetColumn(2,new Vector4(0f,0f,.5f,0f));
            warp.SetColumn(3,ClipColumn(origin,fov));
            return warp;
        }

        static void RenderWithPrompt(OneBit one, RenderTarget final, EyeData eye, bool isLeft)
        {
            var ui = one.linedSettings.preOverlayCamera;
            if (!ProjectPrompt(one.linedSettings))
            {
                one.RenderForMonitor(final);
                return;
            }
            var assets = one.assets;
            var overlay = assets.overlayTexture;
            var original = ui.projectionMatrix;
            var target = ui.targetTexture;
            RenderTargetPool.Temp canvas = null;
            var warp = PromptProjection(eye);
            try
            {
                // The prompt occupies about half the vertical range of the eye.
                // Keep the 450 lines of the original glyph canvas. OneBit uses
                // this template for all the prompt's one-bit diffusion passes.
                // An examiner overlay shares the target and needs its own pixels.
                if (!one.linedSettings.examine)
                {
                    canvas = RenderTargetPool.CreateTemp(overlay.width, overlay.height * 2,
                                                         overlay.format, overlay.filterMode);
                    Util.ClearRenderTexture(canvas.rt, Color.clear);
                    assets.overlayTexture = canvas.rt;
                }
                // The glyphs are pixel art. For parallel views align the origin
                // to a texel so a one-pixel stroke samples the same way in each eye.
                if (Mathf.Abs(warp.m30) + Mathf.Abs(warp.m31) < 0.00001f)
                {
                    float halfWidth = assets.overlayTexture.width * .5f;
                    warp.m03 = Mathf.Round(warp.m03 * halfWidth) / halfWidth;
                }
                ui.projectionMatrix = warp * original;
                if (capture)
                    Log("Prompt " + (isLeft ? "L" : "R") + " name=" + ui.name + " ortho=" + ui.orthographic +
                        " size=" + ui.orthographicSize + " aspect=" + ui.aspect + " depth=" + PromptDepth +
                        " viewport=" + (warp.MultiplyPoint(Vector3.zero)*.5f + Vector3.one*.5f).ToString("F6") +
                        " overlay=" + one.assets.overlayTexture.width + "x" + one.assets.overlayTexture.height);
                one.RenderForMonitor(final);
            }
            finally
            {
                assets.overlayTexture = overlay;
                if (ui.targetTexture != target) ui.targetTexture = target;
                ui.ResetProjectionMatrix();
                if (ui.projectionMatrix != original) ui.projectionMatrix = original;
                if (canvas != null) canvas.Release();
            }
        }
    }
}
