using UnityEngine;

namespace DinnVR
{
    public sealed partial class Driver
    {
        static readonly WalkSampler walking = new WalkSampler();
        static bool smoothWalk = true;

        static void ToggleWalk()
        {
            smoothWalk = !smoothWalk;
            walking.Reset();
            Log("Walking interpolation " + (smoothWalk ? "on" : "off"));
        }

        // WalkwayPhysical publishes a solved rigidbody position to the player each
        // LateUpdate. Use two completed steps. Never blend the XR pose, yaw, eye
        // separation, crouch or interaction camera. Never predict through a wall.
        sealed class WalkSampler
        {
            Transform body;
            int lastFrame;
            float lastTick, step;
            Vector3 from, to, previousDisplay;
            int moving, rawHolds, displayHolds;
            float maxGapMs;
            internal void Reset()
            {
                body = null;
                moving = rawHolds = displayHolds = 0;
                maxGapMs = 0f;
            }

            internal Vector3 Sample(Camera camera, out Transform root)
            {
                root = null;
                var player = Player.instance;
                if (!player || player.mainCamera != camera || !player.motor ||
                    !player.motor.isActiveAndEnabled || !Clock.play.running || Time.fixedDeltaTime <= 0f ||
                    !player.motor.physical || !player.motor.publishedToTransformAtLeastOnce)
                {
                    if (body) Reset();
                    return Vector3.zero;
                }
                var target = player.transform;
                var position = target.position;
                float tick = Time.fixedTime, interval = Time.fixedDeltaTime;
                float elapsed = tick - lastTick;
                float phase = Time.time - tick;
                int id = Time.frameCount;
                var delta = position - to;
                bool advanced = elapsed > 0f;
                // Discontinuities include scene changes, warps, unscheduled motion
                // and missed physics ticks. Rebase without panning across them.
                if (body != target || lastFrame + 1 != id || interval != step ||
                    elapsed < 0f || elapsed > 1.5f * interval || phase < -.002f ||
                    phase > interval + .002f || delta.sqrMagnitude > .0256f ||
                    (!advanced && delta.sqrMagnitude > 1e-8f))
                {
                    body = target;
                    step = interval;
                    from = to = previousDisplay = position;
                }
                else if (advanced)
                {
                    from = to;
                    to = position;
                }
                lastFrame = id;
                lastTick = tick;
                Vector3 shown = smoothWalk ? Vector3.Lerp(from,to,phase / interval) : position;
                if ((to-from).sqrMagnitude > 1e-8f)
                {
                    ++moving;
                    if (delta.sqrMagnitude < 1e-10f) ++rawHolds;
                    if ((shown-previousDisplay).sqrMagnitude < 1e-10f) ++displayHolds;
                }
                previousDisplay = shown;
                maxGapMs = Mathf.Max(maxGapMs,Time.unscaledDeltaTime*1000f);
                if (smoothWalk && camera.transform != body && camera.transform.IsChildOf(body)) root = body;
                return shown-position;
            }

            internal string Report()
            {
                var value = " walkSmooth=" + smoothWalk + " fixedMs=" + (step*1000f).ToString("F3") +
                    " moving=" + moving + " bodyHolds=" + rawHolds + " cameraHolds=" + displayHolds +
                    " maxUnityMs=" + maxGapMs.ToString("F2");
                moving = rawHolds = displayHolds = 0;
                maxGapMs = 0f;
                return value;
            }
        }
    }
}
