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
        const float ExamineDepth = 2.2f;
        const float ExamineHeight = 1.15f;
        static Material examineBlitMaterial;

        static bool ProjectPrompt(OneBit.LinedSettings settings)
        {
            return correctEffects && settings.preOverlayCamera && !settings.nether && settings.soloLayerBits == 0;
        }

        static bool ProjectExamine(OneBit.LinedSettings settings)
        {
            return correctEffects && settings.examine && !settings.nether && settings.soloLayerBits == 0;
        }

        static Vector4 ClipColumn(Vector3 v, Vector4 fov)
        {
            return new Vector4((2f*v.x-(fov.x+fov.y)*v.z)/(fov.y-fov.x),
                               (2f*v.y-(fov.z+fov.w)*v.z)/(fov.w-fov.z),
                               0f, v.z);
        }

        static Matrix4x4 PlaneProjection(EyeData eye, float depth, float height, Vector4 fov)
        {
            var head = Quaternion.Slerp(frame.Left.Rotation,frame.Right.Rotation,.5f);
            var center = (frame.Left.Position + frame.Right.Position) * .5f;
            var inv = Quaternion.Inverse(eye.Rotation);
            var basis = inv * head;
            var origin = inv * (center - eye.Position) / depth + basis * Vector3.forward;
            float halfHeight = .5f * height;
            var warp = new Matrix4x4();
            warp.SetColumn(0,ClipColumn(basis * Vector3.right * (halfHeight * 16f / 9f),fov));
            warp.SetColumn(1,ClipColumn(basis * Vector3.up * halfHeight,fov));
            warp.SetColumn(2,new Vector4(0f,0f,.5f,0f));
            warp.SetColumn(3,ClipColumn(origin,fov));
            return warp;
        }

        static Matrix4x4 PromptProjection(EyeData eye)
        {
            return PlaneProjection(eye, PromptDepth, PromptHeight, eye.Tangents);
        }

        static void WarpOverlayToStereo(RenderTexture source, RenderTexture destination, EyeData eye)
        {
            if (!examineBlitMaterial)
            {
                var shader = Shader.Find("Hidden/BlitCopy");
                if (!shader) shader = Shader.Find("Sprites/Default");
                if (!shader) shader = Shader.Find("Unlit/Texture");
                if (shader)
                {
                    examineBlitMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                }
            }
            if (!examineBlitMaterial) return;

            var prev = RenderTexture.active;
            RenderTexture.active = destination;
            GL.Clear(true, true, Color.clear);
            GL.PushMatrix();
            GL.LoadProjectionMatrix(GL.GetGPUProjectionMatrix(PlaneProjection(eye, ExamineDepth, ExamineHeight, tangents), true));
            GL.LoadIdentity();
            examineBlitMaterial.mainTexture = source;
            examineBlitMaterial.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.TexCoord2(0f, 0f); GL.Vertex3(-1f, -1f, 0f);
            GL.TexCoord2(1f, 0f); GL.Vertex3( 1f, -1f, 0f);
            GL.TexCoord2(1f, 1f); GL.Vertex3( 1f,  1f, 0f);
            GL.TexCoord2(0f, 1f); GL.Vertex3(-1f,  1f, 0f);
            GL.End();
            GL.PopMatrix();
            RenderTexture.active = prev;
        }

        static void RenderWithPrompt(OneBit one, RenderTarget final, EyeData eye, bool isLeft)
        {
            bool doPrompt = ProjectPrompt(one.linedSettings);
            bool doExamine = ProjectExamine(one.linedSettings) && one.assets && one.assets.overlayTexture;
            if (!doPrompt && !doExamine)
            {
                one.RenderForMonitor(final);
                return;
            }
            var assets = one.assets;
            var overlay = assets.overlayTexture;
            var ui = one.linedSettings.preOverlayCamera;
            var original = ui ? ui.projectionMatrix : Matrix4x4.identity;
            var target = ui ? ui.targetTexture : null;
            RenderTargetPool.Temp canvas = null;
            try
            {
                if (doExamine)
                {
                    canvas = RenderTargetPool.CreateTemp(overlay.width, overlay.height,
                                                         overlay.format, overlay.filterMode);
                    WarpOverlayToStereo(overlay, canvas.rt, eye);
                    assets.overlayTexture = canvas.rt;
                }
                else if (doPrompt)
                {
                    // The prompt occupies about half the vertical range of the eye.
                    // Keep the 450 lines of the original glyph canvas.
                    canvas = RenderTargetPool.CreateTemp(overlay.width, overlay.height * 2,
                                                         overlay.format, overlay.filterMode);
                    Util.ClearRenderTexture(canvas.rt, Color.clear);
                    assets.overlayTexture = canvas.rt;
                }
                if (doPrompt && ui)
                {
                    var warp = PromptProjection(eye);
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
                }
                one.RenderForMonitor(final);
            }
            finally
            {
                assets.overlayTexture = overlay;
                if (ui)
                {
                    if (ui.targetTexture != target) ui.targetTexture = target;
                    ui.ResetProjectionMatrix();
                    if (ui.projectionMatrix != original) ui.projectionMatrix = original;
                }
                if (canvas != null) canvas.Release();
            }
        }
    }
}
