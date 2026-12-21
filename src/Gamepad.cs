using System;
using UnityEngine;

namespace DinnVR
{
    public sealed partial class Driver
    {
        // Native macOS GCController bridge so DualSense and other modern gamepads
        // work without legacy Rewired_OSX HID permissions or pre-2020 mappings.
        static readonly bool useNativeGamepad = Application.platform == RuntimePlatform.OSXPlayer;
        static int gamepadFrame = -1;
        static GamepadState gpCur, gpPrev;
        static bool gpActive;
        static float gpRepeatAt;
        static int gpRepeatMask;

        const uint BtnA = 1u << 0;       // Cross / A
        const uint BtnB = 1u << 1;       // Circle / B
        const uint BtnX = 1u << 2;       // Square / X
        const uint BtnY = 1u << 3;       // Triangle / Y
        const uint BtnL1 = 1u << 4;
        const uint BtnR1 = 1u << 5;
        const uint BtnDUp = 1u << 6;
        const uint BtnDDown = 1u << 7;
        const uint BtnDLeft = 1u << 8;
        const uint BtnDRight = 1u << 9;
        const uint BtnMenu = 1u << 10;   // Options / Start
        const uint BtnShare = 1u << 11;  // Create / Share
        const uint BtnL3 = 1u << 12;
        const uint BtnR3 = 1u << 13;

        const float Deadzone = 0.2f;
        const float DigitalThreshold = 0.5f;

        static float Dead(float v)
        {
            float a = Mathf.Abs(v);
            if (a < Deadzone) return 0f;
            return Mathf.Sign(v) * ((a - Deadzone) / (1f - Deadzone));
        }

        static void PollGamepad()
        {
            if (!useNativeGamepad || gamepadFrame == Time.frameCount) return;
            gamepadFrame = Time.frameCount;
            gpPrev = gpCur;
            try
            {
                if (Native.ODVR_PollGamepad(out gpCur) == 0)
                    gpCur = default(GamepadState);
            }
            catch (EntryPointNotFoundException)
            {
                gpCur = default(GamepadState);
            }
            catch (DllNotFoundException)
            {
                gpCur = default(GamepadState);
            }

            if (gpCur.Connected != 0)
            {
                bool anyGp = gpCur.Buttons != 0 ||
                    Mathf.Abs(gpCur.Lx) > Deadzone || Mathf.Abs(gpCur.Ly) > Deadzone ||
                    Mathf.Abs(gpCur.Rx) > Deadzone || Mathf.Abs(gpCur.Ry) > Deadzone ||
                    gpCur.Lt > 0.25f || gpCur.Rt > 0.25f;
                if (anyGp) gpActive = true;
                else if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)) gpActive = false;

                // Share/Create button or L3+R3 recenters VR pose (same as F6).
                bool shareDown = ((gpCur.Buttons & BtnShare) != 0) && ((gpPrev.Buttons & BtnShare) == 0);
                bool sticksCur = (gpCur.Buttons & (BtnL3 | BtnR3)) == (BtnL3 | BtnR3);
                bool sticksPrev = (gpPrev.Buttons & (BtnL3 | BtnR3)) == (BtnL3 | BtnR3);
                if (shareDown || (sticksCur && !sticksPrev))
                    recenter = true;
            }
            else
            {
                gpActive = false;
            }
        }

        static float GamepadAxis(GamepadState s, int actionId)
        {
            if (s.Connected == 0) return 0f;
            switch (actionId)
            {
                case 0: return Dead(s.Lx); // Move X
                case 1: return Dead(s.Ly); // Move Y
                case 2: return Dead(s.Rx); // Look X
                case 3: return Dead(s.Ry); // Look Y
                case 18: // Ui X
                {
                    float d = ((s.Buttons & BtnDRight) != 0 ? 1f : 0f) - ((s.Buttons & BtnDLeft) != 0 ? 1f : 0f);
                    return d != 0f ? d : Dead(s.Lx);
                }
                case 19: // Ui Y
                {
                    float d = ((s.Buttons & BtnDUp) != 0 ? 1f : 0f) - ((s.Buttons & BtnDDown) != 0 ? 1f : 0f);
                    return d != 0f ? d : Dead(s.Ly);
                }
                case 49: return Dead(s.Ry); // Ui Scroll
                default: return 0f;
            }
        }

        static bool GamepadButton(GamepadState s, int actionId)
        {
            if (s.Connected == 0) return false;
            uint b = s.Buttons;
            switch (actionId)
            {
                case 4:  return (b & BtnA) != 0 || s.Rt > DigitalThreshold; // Action
                case 10: return (b & BtnB) != 0; // Ui Back
                case 17: return (b & BtnA) != 0; // Ui Submit
                case 18: return GamepadAxis(s, 18) > DigitalThreshold; // Ui X+
                case 19: return GamepadAxis(s, 19) > DigitalThreshold; // Ui Y+
                case 21: return (b & BtnL1) != 0; // Ui PagePrev
                case 22: return (b & BtnR1) != 0; // Ui PageNext
                case 27: return (b & BtnMenu) != 0; // Pause
                case 28: return (b & BtnY) != 0; // Manifest (Book)
                case 37: return (b & BtnDUp) != 0 || s.Ry > DigitalThreshold; // Ui ScrollUp
                case 38: return (b & BtnDDown) != 0 || s.Ry < -DigitalThreshold; // Ui ScrollDown
                case 44: return (b & BtnA) != 0; // Ui MouseButton
                case 50: return (b & BtnX) != 0; // Ui Toc
                case 51: return s.Rx < -DigitalThreshold; // Ui PagePrevStick
                case 52: return s.Rx > DigitalThreshold; // Ui PageNextStick
                case 53: return s.Lt > 0.4f; // Zoom
                default: return false;
            }
        }

        static bool GamepadNegButton(GamepadState s, int actionId)
        {
            if (s.Connected == 0) return false;
            if (actionId == 18) return GamepadAxis(s, 18) < -DigitalThreshold;
            if (actionId == 19) return GamepadAxis(s, 19) < -DigitalThreshold;
            return false;
        }

        static int NameToActionId(string name)
        {
            switch (name)
            {
                case "Move X": return 0;
                case "Move Y": return 1;
                case "Look X": return 2;
                case "Look Y": return 3;
                case "Action": return 4;
                case "Ui Back": case "UICancel": return 10;
                case "Ui Submit": case "UISubmit": return 17;
                case "Ui X": case "UIHorizontal": return 18;
                case "Ui Y": case "UIVertical": return 19;
                case "Ui PagePrev": return 21;
                case "Ui PageNext": return 22;
                case "Pause": return 27;
                case "Manifest": return 28;
                case "Ui ScrollUp": return 37;
                case "Ui ScrollDown": return 38;
                case "Ui MouseButton": return 44;
                case "Ui Scroll": return 49;
                case "Ui Toc": return 50;
                case "Ui PagePrevStick": return 51;
                case "Ui PageNextStick": return 52;
                case "Zoom": return 53;
                default: return -1;
            }
        }

        public static bool PlayerGetButton(Rewired.Player player, int actionId)
        {
            if (player.GetButton(actionId)) return true;
            PollGamepad();
            return GamepadButton(gpCur, actionId);
        }

        public static bool PlayerGetButtonDown(Rewired.Player player, int actionId)
        {
            if (player.GetButtonDown(actionId)) return true;
            PollGamepad();
            return GamepadButton(gpCur, actionId) && !GamepadButton(gpPrev, actionId);
        }

        public static bool PlayerGetButtonUp(Rewired.Player player, int actionId)
        {
            if (player.GetButtonUp(actionId)) return true;
            PollGamepad();
            return !GamepadButton(gpCur, actionId) && GamepadButton(gpPrev, actionId);
        }

        public static bool PlayerGetButtonRepeating(Rewired.Player player, int actionId)
        {
            if (player.GetButtonRepeating(actionId)) return true;
            PollGamepad();
            bool cur = GamepadButton(gpCur, actionId);
            if (!cur) return false;
            bool prev = GamepadButton(gpPrev, actionId);
            float now = Time.realtimeSinceStartup;
            if (!prev)
            {
                gpRepeatMask = actionId;
                gpRepeatAt = now + 0.4f;
                return true;
            }
            if (gpRepeatMask == actionId && now >= gpRepeatAt)
            {
                gpRepeatAt = now + 0.12f;
                return true;
            }
            return false;
        }

        public static bool PlayerGetNegativeButtonDown(Rewired.Player player, int actionId)
        {
            if (player.GetNegativeButtonDown(actionId)) return true;
            PollGamepad();
            return GamepadNegButton(gpCur, actionId) && !GamepadNegButton(gpPrev, actionId);
        }

        public static float PlayerGetAxis(Rewired.Player player, int actionId)
        {
            float orig = player.GetAxis(actionId);
            PollGamepad();
            float gp = GamepadAxis(gpCur, actionId);
            return Mathf.Abs(gp) > Mathf.Abs(orig) ? gp : orig;
        }

        public static bool PlayerGetAnyButton(Rewired.Player player)
        {
            if (player.GetAnyButton()) return true;
            PollGamepad();
            return gpCur.Connected != 0 && (gpCur.Buttons != 0 || gpCur.Lt > DigitalThreshold || gpCur.Rt > DigitalThreshold);
        }

        public static bool PlayerGetButtonDownName(Rewired.Player player, string actionName)
        {
            if (player.GetButtonDown(actionName)) return true;
            PollGamepad();
            int id = NameToActionId(actionName);
            return id >= 0 && GamepadButton(gpCur, id) && !GamepadButton(gpPrev, id);
        }

        public static bool PlayerGetNegativeButtonDownName(Rewired.Player player, string actionName)
        {
            if (player.GetNegativeButtonDown(actionName)) return true;
            PollGamepad();
            int id = NameToActionId(actionName);
            return id >= 0 && GamepadNegButton(gpCur, id) && !GamepadNegButton(gpPrev, id);
        }

        public static bool SuppressMouseActive()
        {
            if (!useNativeGamepad) return false;
            PollGamepad();
            return gpCur.Connected != 0 && gpActive;
        }

        static readonly System.Reflection.PropertyInfo controllerMouseProp =
            typeof(RInput).GetProperty("controllerMouseEnabledForOneFrame",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

        public static bool UpdateGamepadCursor()
        {
            if (!useNativeGamepad) return false;
            PollGamepad();
            if (gpCur.Connected == 0 || !gpActive) return false;
            bool enabled = controllerMouseProp != null && (bool)controllerMouseProp.GetValue(null, null);
            if (enabled)
            {
                float dt = Clock.active != null ? Clock.active.deltaTime : Time.unscaledDeltaTime;
                float sx = (float)Resolution.screenW / Mathf.Max(1, Resolution.bufferW);
                float sy = (float)Resolution.screenH / Mathf.Max(1, Resolution.bufferH);
                float dx = GamepadAxis(gpCur, 18) * dt * 300f * sx;
                float dy = GamepadAxis(gpCur, 19) * dt * 300f * sy;
                var pos = RInput.mousePosition;
                RInput.mousePosition = new Vector2(pos.x + dx, pos.y + dy);
            }
            return true;
        }

        public static string GamepadActionName(string actionId)
        {
            if (!useNativeGamepad) return null;
            PollGamepad();
            if (gpCur.Connected == 0) return null;
            switch (actionId)
            {
                case "Action": return "Joy Cross";
                case "Ui Submit": case "UISubmit": case "Ui MouseButton": return "Joy Cross";
                case "Ui Back": case "UICancel": return "Joy Circle";
                case "Manifest": return "Joy Triangle";
                case "Ui Toc": return "Joy Square";
                case "Ui PagePrev": case "Ui PagePrevStick": return "Joy L1";
                case "Ui PageNext": case "Ui PageNextStick": return "Joy R1";
                case "Zoom": return "Joy L2";
                case "Pause": return "Joy Options";
                default: return null;
            }
        }

        public static float PlayerGetAxisRawName(Rewired.Player player, string actionName)
        {
            float orig = player.GetAxisRaw(actionName);
            PollGamepad();
            int id = NameToActionId(actionName);
            if (id < 0) return orig;
            float gp = GamepadAxis(gpCur, id);
            return Mathf.Abs(gp) > Mathf.Abs(orig) ? gp : orig;
        }
    }
}
