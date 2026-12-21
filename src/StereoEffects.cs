using System;
using System.IO;
using UnityEngine;

namespace DinnVR
{
    public sealed partial class Driver
    {
        static readonly int moonProperty = Shader.PropertyToID("_MoonViewportX");
        static OneBit markerOwner;
        static Sparkle marker;
        static Vector3 markerViewport;
        static Sky activeSky;
        static Material ocean;
        static float desktopMoon;
        static bool correctEffects = true;

        public static Vector4 FixCurtain(OneBit.CurtainSettings curtain, Vector4 value)
        {
            if (eyeActive && correctEffects && curtain != null && !curtain.useWorldCenter)
            {
                value.x = -(tangents.x + tangents.y) / (tangents.y - tangents.x);
                value.y = -(tangents.z + tangents.w) / (tangents.w - tangents.z);
            }
            return value;
        }

        public static void RememberSparkle(OneBit owner, Sparkle selected, Vector3 desktopViewport)
        {
            markerOwner = owner;
            marker = selected;
            markerViewport = desktopViewport;
        }

        public static void RememberSky(Material material, string property, float x, Sky sky)
        {
            material.SetFloat(property,x);
            if (activeSky != sky || ocean != material)
            {
                if (sea != null) sea.Release();
                sea = null;
                try { sea = new OceanSurface(sky,material); }
                catch (Exception ex) { Log("OceanMoon using per-eye horizon " + ex.Message); }
            }
            activeSky = sky;
            ocean = material;
            desktopMoon = x;
        }

        static void ToggleEffects()
        {
            correctEffects = !correctEffects;
            Log("Per-eye effects " + (correctEffects ? "on" : "off"));
        }

        // Snapshot the shared desktop state once. Nothing from the first eye should
        // change selection, clipping or animation for the second eye or F8.
        struct StereoEffects
        {
            readonly OneBit.LinedSettings settings;
            readonly Material water;
            readonly bool selected, record, sparkle;
            readonly Vector3 world, bearing;
            readonly Vector2 pos;
            readonly float radius, depth, fovScale, originalMoon;
            internal string Details;

            internal StereoEffects(OneBit owner, Camera camera, bool log)
            {
                settings = owner.linedSettings;
                sparkle = settings.sparkle;
                selected = sparkle && markerOwner == owner && marker;
                world = selected ? marker.transform.position : Vector3.zero;
                pos = settings.sparkleScreenPos;
                radius = settings.sparkleScreenRadius;
                depth = settings.sparkleDepth01;
                fovScale = Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f) * 2f;
                water = activeSky && activeSky.oneBit == owner && ocean ? ocean : null;
                originalMoon = desktopMoon;
                bearing = water ? Vector3.ProjectOnPlane(-activeSky.transform.right,Vector3.up).normalized : Vector3.zero;
                waterPasses = 0;
                skyForEye = correctEffects && water && sea != null && sea.Valid ? sea : null;
                record = log;
                Details = null;
            }

            internal void Project(Camera camera, bool first)
            {
                isLeftPass = first;
                float moon = originalMoon;
                if (correctEffects)
                {
                    if (water)
                    {
                        var horizon = camera.WorldToViewportPoint(camera.transform.position + 1000f * bearing);
                        moon = horizon.z > 0.01f ? horizon.x : -1f;
                        water.SetFloat(moonProperty, moon);
                    }
                    if (selected)
                    {
                        var projected = camera.WorldToViewportPoint(world);
                        settings.sparkle = projected.z > camera.nearClipPlane;
                        settings.sparkleScreenPos = projected;
                        settings.sparkleDepth01 = Mathf.InverseLerp(camera.nearClipPlane, 50f, projected.z);
                        settings.sparkleScreenRadius = radius * Mathf.Max(1f,markerViewport.z) /
                            Mathf.Max(1f,projected.z) * fovScale / (tangents.w - tangents.z);
                    }
                }
                if (!record) return;
                var text = "Effects " + (first ? "L" : "R") + " active=" + correctEffects +
                    " FOV=" + tangents.ToString("F5") + " moon=" + (water ? moon.ToString("F6") : "none") +
                    " worldMask=" + (skyForEye != null) + " original=" + originalMoon.ToString("F6") + " bearing=" + bearing.ToString("F4") +
                    " sparkle=" + settings.sparkle + (selected ? " world=" + world.ToString("F5") +
                    " viewport=" + settings.sparkleScreenPos.ToString("F6") + " radius=" + settings.sparkleScreenRadius +
                    " depth=" + settings.sparkleDepth01 + " original=" + markerViewport.ToString("F5") : "");
                Details = first ? text : Details + Environment.NewLine + text;
                Log(text);
            }

            internal void Restore()
            {
                skyForEye = null;
                if (water) water.SetFloat(moonProperty,originalMoon);
                settings.sparkle = sparkle;
                settings.sparkleScreenPos = pos;
                settings.sparkleScreenRadius = radius;
                settings.sparkleDepth01 = depth;
            }
        }

        static void ArchiveCapture(string mode, int unityFrame, string detail)
        {
            try
            {
                string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + mode + "-" + unityFrame;
                string path = Path.Combine(Path.Combine(logs,"captures"),name);
                Directory.CreateDirectory(path);
                foreach (var file in mode == "panel" ? new[] { "panel.png" } : new[] { "left.png", "right.png" })
                    File.Copy(Path.Combine(logs,file),Path.Combine(path,file));
                File.WriteAllText(Path.Combine(path,"frame.txt"),previousMode + Environment.NewLine + detail);
                Log("Capture " + name);
            }
            catch (Exception ex) { Log("Capture archive unavailable " + ex.Message); }
        }
    }
}
