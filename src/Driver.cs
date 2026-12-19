using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace DinnVR
{
    public sealed partial class Driver : MonoBehaviour
    {
        static readonly string root = Path.GetFullPath(Path.Combine(Application.dataPath,
            Application.platform == RuntimePlatform.OSXPlayer ? "../../.." : "../.."));
        static readonly string logs = Path.Combine(root,"logs");
        static readonly bool test = Environment.GetEnvironmentVariable("DINNVR_TEST") == "1";
        static readonly bool runtimeCheck = test && Environment.GetEnvironmentVariable("DINNVR_HARDWARE_CHECK") == "1";
        static readonly Image left = new Image(), right = new Image(), panel = new Image(), color = new Image();
        static readonly Image probe = new Image();
        static Driver instance;
        static IntPtr endEvent;
        static bool initialized, opened, disabled, centered, eyeActive, recenter, stereo, forcePanel, capture;
        static bool hasMenuPose;
        static OverlayPose menuPose;
        static int width, height, renderedFrame = -1, lastAttempt = -1, layers;
        static int pairs, panels;
        static uint resolution = 100;
        static float pairTime, nextAttempt, lastPoseTime, scale = 1f;
        static float bootTime;
        static Vector3 origin, headOffset, gazeTranslation;
        static Camera gazeCamera;
        static MouseLook trackedLook;
        static int gazeFrame = -1;
        static Quaternion centerYawInv, tracked;
        static Vector4 tangents;
        static string previousMode;
        static Camera current;
        static FrameData frame;

        public static string SavePath() { return Path.Combine(Path.Combine(root,"saves"), test ? "test" : "play"); }
        public static bool InTest() { return test; }
        public static void SetCursorLock(CursorLockMode mode) { if (!test) Cursor.lockState = mode; }
        public static int BufferWidth() { return eyeActive ? width : 800; }
        public static int BufferHeight() { return eyeActive ? height : 450; }
        public static bool InEye() { return eyeActive; }
        public static float RealTime() { return eyeActive ? pairTime : Time.realtimeSinceStartup; }

        public static void ConfigureWindow()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            if (Screen.fullScreen) Screen.SetResolution(1280,720,false);
        }

        static bool Tracking { get { return centered && opened && !disabled && !forcePanel && Time.realtimeSinceStartup - lastPoseTime < 0.5f; } }
        public static bool UseTrackedLook(MouseLook look)
        {
            if (!Player.instance || Player.instance.cameraMouseLook != look ||
                look.axes != MouseLook.RotationAxes.MouseY) return false;
            if (!Tracking)
            {
                if (trackedLook == look)
                {
                    look.transform.localRotation = Quaternion.Euler(-look.rotationY, 0f, 0f);
                    trackedLook = null;
                }
                return false;
            }
            trackedLook = look;
            look.transform.localRotation = tracked;
            look.rotationY = -Mathf.DeltaAngle(0f, tracked.eulerAngles.x);
            return true;
        }

        public static Vector3 FilterBob(HeadMotion.Id id, Vector3 offset)
        {
            return Tracking && (id == HeadMotion.Id.FromWalk || id == HeadMotion.Id.FromWaves) ? Vector3.zero : offset;
        }

        public static void UpdateGaze(Player player, HeadMotion motion)
        {
            // The game rebuilds this local position each LateUpdate. Use the latest head
            // center for game raycasts, then remove this offset before applying the new eyes.
            gazeCamera = null;
            if (Tracking && player && player.mainCamera &&
                (player.mainCamera.transform == motion.transform || player.mainCamera.transform.IsChildOf(motion.transform)))
            {
                gazeCamera = player.mainCamera;
                gazeFrame = Time.frameCount;
                gazeTranslation = Geometry.Yaw(player.transform.rotation) * headOffset;
                motion.transform.position += gazeTranslation;
            }
            player.UpdateMainCameraFrustumPlanes();
        }

        public static Matrix4x4 Perspective(float fov, float aspect, float near, float far)
        {
            return eyeActive ? Geometry.Frustum(tangents, near, far) : Matrix4x4.Perspective(fov, aspect, near, far);
        }

        public static void DrawLayer(Camera camera)
        {
            if (eyeActive && camera == current)
            {
                // RenderLayer changes clip distances (and the sky origin) before each draw.
                camera.projectionMatrix = Geometry.Frustum(tangents, camera.nearClipPlane, camera.farClipPlane);
                camera.useOcclusionCulling = false;
                ++layers;
                if (skyForEye != null && skyForEye.Applies(camera))
                {
                    skyForEye.Render(camera);
                    return;
                }
            }
            camera.Render();
        }

        static void Log(string text)
        {
            Debug.Log("[DinnVR] " + text);
            try { File.AppendAllText(Path.Combine(logs,"DinnVR.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + Environment.NewLine); }
            catch (IOException) { }
        }

        static void Init()
        {
            Directory.CreateDirectory(logs);
            Directory.CreateDirectory(SavePath());
            File.WriteAllText(Path.Combine(logs,"DinnVR.log"), "");
            ConfigureWindow();
            bootTime = Time.realtimeSinceStartup;
            var host = new GameObject("Obra Dinn VR");
            DontDestroyOnLoad(host);
            instance = host.AddComponent<Driver>();
            uint requested;
            if (uint.TryParse(Environment.GetEnvironmentVariable("DINNVR_PERCENT"),out requested))
                resolution = (uint)Mathf.Clamp((int)requested, 40, 125);
            Log("Unity " + Application.unityVersion + " " + SystemInfo.graphicsDeviceType +
                " " + SystemInfo.graphicsDeviceName + " " + QualitySettings.activeColorSpace +
                " percent=" + resolution + " saves=" + SavePath() + " prefs=" + Application.persistentDataPath);
            bool isMac = Application.platform == RuntimePlatform.OSXPlayer;
            bool rendererOk = isMac
                ? (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal && IntPtr.Size == 8)
                : (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 && IntPtr.Size == 4);
            if (!rendererOk ||
                Marshal.SizeOf(typeof(FrameData)) != 104 || Marshal.SizeOf(typeof(OverlayPose)) != 28 ||
                Native.ODVR_AbiVersion() != Native.AbiVersion) throw new InvalidOperationException("Incompatible renderer or bridge");
            endEvent = Native.ODVR_RenderEvent();
            if (endEvent == IntPtr.Zero) throw new InvalidOperationException("No render callbacks");
            initialized = true;
        }

        static bool Wait()
        {
            if (!opened)
            {
                if (Time.realtimeSinceStartup < nextAttempt) return false;
                nextAttempt = Time.realtimeSinceStartup + 4f;
                probe.Ensure(16, 16);
                opened = Native.Open(probe.Pointer, Path.Combine(logs,"OpenXR.log"), resolution) == 1;
                Log("OpenXR host started=" + opened);
                if (!opened) return false;
                centered = false;
                hasMenuPose = false;
            }
            int result = Native.ODVR_Wait(out frame);
            if (result < 0)
            {
                Log("XR reset, status=" + result);
                opened = false;
                nextAttempt = Time.realtimeSinceStartup + 3f;
                if (result == -2) disabled = true;
            }
            return result > 0;
        }

        static void Locate()
        {
            var head = Quaternion.Slerp(frame.Left.Rotation, frame.Right.Rotation, 0.5f);
            var position = (frame.Left.Position + frame.Right.Position) * 0.5f;
            if (!centered || recenter)
            {
                Geometry.Check(frame.Left);
                Geometry.Check(frame.Right);
                centerYawInv = Quaternion.Inverse(Geometry.Yaw(head));
                origin = position;
                recenter = false;
                centered = true;
                hasMenuPose = false;
                Log("Center " + origin.ToString("F4") + " heading=" + Geometry.Yaw(head).eulerAngles +
                    " L=" + frame.Left.Tangents.ToString("F4") + " R=" + frame.Right.Tangents.ToString("F4"));
            }
            tracked = centerYawInv * head;
            headOffset = centerYawInv * ((position - origin) * scale);
            lastPoseTime = Time.realtimeSinceStartup;
            if (!hasMenuPose)
            {
                Quaternion facing = Geometry.Yaw(head);
                menuPose = new OverlayPose(position + facing * new Vector3(0f,-0.035f,1.3f), facing);
                hasMenuPose = true;
            }
            width = frame.Width;
            height = frame.Height;
        }

        // Called in place of the single RenderForMonitor in Monitor.OnPreRender.
        // Every other OneBit user (e.g. book photographs) keeps the original render path.
        public static void Draw(OneBit one, RenderTarget final, Monitor monitor)
        {
            if (disabled || lastAttempt == Time.frameCount) { one.RenderForMonitor(final); return; }
            lastAttempt = Time.frameCount;
            bool waiting = false, produced = false;
            var saved = RenderTexture.active;
            try
            {
                if (!initialized)
                {
                    Init();
                    if (Application.platform == RuntimePlatform.OSXPlayer)
                    {
                        one.RenderForMonitor(final);
                        GL.IssuePluginEvent(endEvent, 0);
                        return;
                    }
                }
                waiting = Wait();
                if (waiting)
                {
                    if (frame.CanRender != 0)
                    {
                        Locate();
                        bool world = !forcePanel && one.mode == OneBit.Mode.Lined && one.sourceCamera &&
                            !one.sourceCamera.orthographic && !(Game.instance && Game.instance.dialog && Game.instance.dialog.isPlayingFullscreen);
                        string mode = one.gameObject.scene.name + " " + one.mode + (world ? " stereo" : " panel");
                        if (mode != previousMode)
                        {
                            Log("Mode " + mode + " source=" + one.sourceCamera.name + " player=" +
                                (Player.instance && Player.instance.mainCamera == one.sourceCamera) + " vSync=" + QualitySettings.vSyncCount +
                                " fpsLimit=" + Application.targetFrameRate);
                            previousMode = mode;
                        }
                        if (world) DrawPair(one,final,monitor);
                        else DrawScreen(one,final,monitor);
                        renderedFrame = Time.frameCount;
                        stereo = world;
                        produced = true;
                    }
                }
            }
            catch (Exception ex)
            {
                disabled = true;
                Log("VR disabled after " + ex);
            }
            finally
            {
                RenderTexture.active = saved;
                if (waiting)
                {
                    if (Application.platform == RuntimePlatform.OSXPlayer) GL.Flush();
                    GL.IssuePluginEvent(endEvent, frame.Token);
                }
            }
            if (!produced && !(opened && stereo && renderedFrame >= 0 && Time.frameCount-renderedFrame <= 2))
            {
                stereo = false;
                one.RenderForMonitor(final);
            }
        }

        static void Colorize(Monitor monitor, RenderTexture raw, Image target)
        {
            color.Ensure(raw.width,raw.height);
            if (Monitor.blackingOut) Util.ClearRenderTexture(color.Texture, Settings.colorBlack);
            else
            {
                Material material = monitor.monitorMaterial;
                material.SetVector("_MonitorViewportScale", new Vector4(1f,1f,0f,0f));
                material.SetFloat("_EdgeBlurStep",0f);
                RenderTarget.Blit(raw, color.Texture, material, 1);
            }
            target.CopyFlipped(color.Texture);
        }

        static void DrawScreen(OneBit one, RenderTarget final, Monitor monitor)
        {
            walking.Reset();
            one.RenderForMonitor(final);
            Colorize(monitor, final.rt, panel);
            Native.ODVR_QueueFrame(frame.Token, Time.frameCount, 0, panel.Pointer, IntPtr.Zero, ref menuPose);
            ++panels;
            if (capture || (test && !runtimeCheck && panels == 25))
            {
                color.Capture(Path.Combine(logs, "panel.png"));
                if (capture && !test) ArchiveCapture("panel", Time.frameCount, "Panel " + previousMode);
                capture = false;
            }
        }

        static void DrawPair(OneBit one, RenderTarget final, Monitor monitor)
        {
            var camera = one.sourceCamera;
            var tr = camera.transform;
            // Keep the game camera at its unmodified local pose between draws.
            var oldPos = tr.localPosition;
            var oldRot = tr.localRotation;
            var basePos = tr.position;
            if (gazeCamera == camera && gazeFrame == Time.frameCount) basePos -= gazeTranslation;
            var baseYaw = Geometry.Yaw(Player.instance && Player.instance.mainCamera == camera ?
                Player.instance.transform.rotation : tr.rotation);
            var trackingToGame = baseYaw * centerYawInv;
            Transform body;
            Vector3 correction = walking.Sample(camera, out body);
            var priorLocal = body ? body.localPosition : Vector3.zero;
            bool shiftBody = body && correction.sqrMagnitude > 1e-12f;
            basePos += correction;
            var oldTarget = camera.targetTexture;
            var oldFov = camera.fieldOfView;
            var oldAspect = camera.aspect;
            var oldNear = camera.nearClipPlane;
            var oldFar = camera.farClipPlane;
            var oldClear = camera.clearFlags;
            var oldBackground = camera.backgroundColor;
            var oldPath = camera.renderingPath;
            var oldMask = camera.cullingMask;
            var oldDepth = camera.depthTextureMode;
            bool oldCulling = camera.useOcclusionCulling;
            bool fringe = one.linedSettings.distortFringe;
            float zoom = Player.instance && Player.instance.mainCamera == camera ? Mathf.Lerp(0.65f,1f,Player.cameraFovT) : 1f;
            bool record = pairs == 0 || pairs % 300 == 0 || capture || (test && !runtimeCheck && pairs == 60);
            bool save = capture || (test && !runtimeCheck && pairs == 60);
            int first = Time.frameCount;
            var effects = new StereoEffects(one, camera, record);
            var leftPos = basePos + trackingToGame * ((frame.Left.Position-origin) * scale);
            var rightPos = basePos + trackingToGame * ((frame.Right.Position-origin) * scale);
            try
            {
                // Keep body-attached visuals at the same relative depth as the
                // camera. Restore the exact game transform before leaving the pair.
                if (shiftBody) body.position += correction;
                eyeActive = true;
                current = camera;
                pairTime = Time.realtimeSinceStartup;
                one.linedSettings.distortFringe = false;
                camera.nearClipPlane = Mathf.Min(oldNear,0.04f);
                camera.aspect = (float)width / height;
                RenderEye(one, final, monitor, frame.Left, leftPos, trackingToGame, zoom, left, ref effects);
                int leftLayers = layers;
                if (save) color.Capture(Path.Combine(logs,"left.png"));
                int second = Time.frameCount;
                RenderEye(one, final, monitor, frame.Right, rightPos, trackingToGame, zoom, right, ref effects);
                if (save) color.Capture(Path.Combine(logs,"right.png"));
                if (first != second || Time.frameCount != second || layers != leftLayers || layers == 0 ||
                    left.Pointer == right.Pointer || final.rt.width != width || final.rt.height != height)
                    throw new InvalidOperationException("Incomplete eye pair");
                Native.ODVR_QueueFrame(frame.Token, first, second, left.Pointer, right.Pointer,ref menuPose);
                ++pairs;
                if (record)
                {
                    var description = "Pair " + pairs + " token=" + frame.Token + " Unity=" + first + "/" + second + " draws=" +
                        leftLayers + "/" + layers + " " + width + "x" + height + " yaw=" + baseYaw.eulerAngles.y +
                        " head=" + tracked.eulerAngles.ToString("F2") + " L=" + leftPos.ToString("F4") +
                        " R=" + rightPos.ToString("F4") + " IPD=" + (leftPos-rightPos).magnitude +
                        " near=" + camera.nearClipPlane + " gameFov=" + oldFov + " zoom=" + zoom +
                        " gaze=" + (gazeCamera == camera) + "/" + (Player.instance && trackedLook && trackedLook == Player.instance.cameraMouseLook) +
                        " aimError=" + Quaternion.Angle(baseYaw * tracked, tr.parent.rotation * oldRot) + " waterPasses=" + waterPasses + walking.Report() + " saved=" + save;
                    description += " dots=" + (worldDots ? "world" : "desktop") + " tile=" + one.assets.ditherTexture.width +
                        " diffusion=" + (one.clearing != null) + " gameTime=" + Time.time.ToString("F4");
                    if (one.linedSettings.preOverlayCamera)
                        description += " prompt=" + (ProjectPrompt(one.linedSettings) ? "stereo depthM=" + PromptDepth : "desktop");
                    Log(description);
                    if (save && (!test || capture))
                        ArchiveCapture("stereo", first, description + Environment.NewLine + effects.Details);
                }
                capture = false;
                hasMenuPose = false;
            }
            finally
            {
                eyeActive = false;
                Shader.SetGlobalVector(dotRay,Vector4.zero);
                current = null;
                if (shiftBody && body) body.localPosition = priorLocal;
                effects.Restore();
                one.linedSettings.distortFringe = fringe;
                tr.localPosition = oldPos;
                tr.localRotation = oldRot;
                camera.targetTexture = oldTarget;
                camera.fieldOfView = oldFov;
                camera.aspect = oldAspect;
                camera.nearClipPlane = oldNear;
                camera.farClipPlane = oldFar;
                camera.clearFlags = oldClear;
                camera.backgroundColor = oldBackground;
                camera.renderingPath = oldPath;
                camera.cullingMask = oldMask;
                camera.depthTextureMode = oldDepth;
                camera.useOcclusionCulling = oldCulling;
                camera.ResetProjectionMatrix();
                if (Player.instance && Player.instance.mainCamera == camera) Player.instance.UpdateMainCameraFrustumPlanes();
            }
        }

        static void RenderEye(OneBit one, RenderTarget final, Monitor monitor, EyeData eye, Vector3 position,
                              Quaternion trackingToGame, float zoom, Image output, ref StereoEffects effects)
        {
            layers = 0;
            current.transform.position = position;
            current.transform.rotation = trackingToGame * eye.Rotation;
            tangents = eye.Tangents * zoom;
            current.fieldOfView = (Mathf.Atan(tangents.w)-Mathf.Atan(tangents.z)) * Mathf.Rad2Deg;
            current.projectionMatrix = Geometry.Frustum(tangents,current.nearClipPlane,current.farClipPlane);
            effects.Project(current, output == left);
            SetDots(one,current);
            RenderWithPrompt(one, final, eye, output == left);
            Colorize(monitor,final.rt,output);
        }

        public static bool Mirror(Monitor monitor, RenderTexture destination)
        {
            if (!stereo || !opened || !left.Texture || disabled || renderedFrame < Time.frameCount - 2) return false;
            if (Monitor.blackingOut) Util.ClearRenderTexture(destination,Settings.colorBlack);
            else
            {
                float h = Mathf.Min(1f, (float)width * Screen.height / (height * Screen.width));
                Graphics.Blit(left.Texture,destination,new Vector2(1f,-h),new Vector2(0f,0.5f + 0.5f*h));
            }
            return true;
        }

        void Update()
        {
            if (test) TestStep();
            if (test) return;
            if (Input.GetKeyDown(KeyCode.F4)) ToggleDots();
            if (Input.GetKeyDown(KeyCode.F5)) ToggleWalk();
            if (Input.GetKeyDown(KeyCode.F6)) recenter = true;
            if (Input.GetKeyDown(KeyCode.F7)) ToggleEffects();
            if (Input.GetKeyDown(KeyCode.F8)) { forcePanel = !forcePanel; hasMenuPose = false; }
            if (Input.GetKeyDown(KeyCode.F9)) capture = true;
        }

        bool testLoad;
        HelpIris testIris;
        HelpIris.Kind testHint;
        float pollAt;
        void TestStep()
        {
            AudioListener.volume = 0f;
            if (runtimeCheck && Time.realtimeSinceStartup - bootTime > 24f)
            {
                Application.Quit();
                return;
            }
            if (!testLoad && (panels >= 40 || (runtimeCheck && Time.realtimeSinceStartup - bootTime > 4f)))
            {
                testLoad = true;
                Log("Loading private test save");
                Settings.activeSaveId = "P1";
                SaveData.it.Reset();
                if (SaveData.CanLoad("P1")) Game.LoadSave("P1");
                else Game.LoadStartingShip();
            }
            // Exercise the real key glyph and localized label without charging
            // gameplay timers or clearing the player's tutorial history.
            if (runtimeCheck) return;
            if (testHint != HelpIris.Kind.None && Player.instance)
            {
                if (!testIris) testIris = UnityEngine.Object.FindObjectOfType<HelpIris>();
                if (testIris) testIris.SendMessage("Show", testHint, SendMessageOptions.RequireReceiver);
            }
            if (Time.realtimeSinceStartup < pollAt) return;
            pollAt = Time.realtimeSinceStartup + 0.25f;
            var request = Path.Combine(logs, "test-command.txt");
            if (!File.Exists(request)) return;
            var cmd = File.ReadAllText(request).Trim();
            File.Delete(request);
            Log("Test " + cmd);
            switch (cmd)
            {
                case "quit": Application.Quit(); break;
                case "capture": capture = true; break;
                case "dots": ToggleDots(); break;
                case "freeze": Time.timeScale = 0f; break;
                case "thaw": Time.timeScale = 1f; break;
                case "walking": ToggleWalk(); break;
                case "effects": ToggleEffects(); break;
                case "hint-off": testHint = HelpIris.Kind.None; break;
                case "hint-zoom": testHint = HelpIris.Kind.Zoom; break;
                case "hint-book": testHint = HelpIris.Kind.ZoomBook; break;
                case "hint-watch": testHint = HelpIris.Kind.WatchBook; break;
                case "hint-action": testHint = HelpIris.Kind.StartHunt; break;
                case "center": recenter = true; break;
                case "panel": forcePanel = !forcePanel; hasMenuPose = false; break;
                case "book": if (Game.instance) Game.instance.ShowBook(); break;
                case "close": if (Game.instance) Game.instance.CloseBook(); break;
                case "resume": if (Game.instance) Game.instance.DebugActivatePlayScene(); break;
                case "moment": if (Game.instance && Game.isExploring) Game.LoadMomentScene("d090-fate-m03-captain"); break;
                case "ship": if (Game.instance && Game.isInMoment) Game.LoadExploringScene(); break;
                case "intro": Game.LoadIntro(); break;
                case "title": Game.LoadTitle(); break;
            }
        }

        void OnApplicationQuit()
        {
            disabled = true;
            if (opened)
            {
                Native.ODVR_Stop();
            }
            Log("Quit pairs=" + pairs + " panels=" + panels);
        }
    }
}
