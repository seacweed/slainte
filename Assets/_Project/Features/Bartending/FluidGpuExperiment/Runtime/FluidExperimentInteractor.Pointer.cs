using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Slainte.Bartending.FluidGpuExperiment
{
    public sealed partial class FluidExperimentInteractor
    {
        public Vector2 LogicalPointerScreen { get; private set; }
        public bool PointerCaptured { get; private set; }
        public bool PointerHandoffPending { get; private set; }
        public Vector2 DisplayedPointerScreen => PointerCaptured && Held != null && inputCamera != null
            ? (Vector2)WorldToScreen(Held.transform.TransformPoint(Held.rotationPivotLocal))
            : LogicalPointerScreen;
        private Mouse capturedMouse;
        private uint pointerInputUpdate;
        private bool pointerInputRead, nativeCursorOwned, rebasePointerOnResume, requirePointerRelease;
        private CursorLockMode previousCursorLock;
        private bool previousCursorVisible;
        private Vector2 pointerWarpTarget;
        private float pointerHandoffStarted;
        private bool retriedHandoff;
        private Vector2 previousHandoffAbsolute;
        private int stationaryHandoffUpdates;
        private Texture2D pointerTexture;
        private readonly List<RaycastResult> pointerHits = new List<RaycastResult>();
        private PointerEventData pointerEvent;
        private EventSystem pointerEventSystem;

        private bool ReadPointerInput(Mouse mouse, out Vector2 screen, out Vector2 delta)
        {
            bool fresh = !pointerInputRead || pointerInputUpdate != InputState.updateCount;
            pointerInputRead = true;
            pointerInputUpdate = InputState.updateCount;
            delta = fresh ? mouse.delta.ReadValue() : Vector2.zero;
            Vector2 absolute = mouse.position.ReadValue();
            if (rebasePointerOnResume)
            {
                RebaseFollowPointer(absolute);
                rebasePointerOnResume = false;
            }
            if (PointerHandoffPending && fresh) AdvancePointerHandoff(absolute, delta);
            if (!PointerCaptured && !PointerHandoffPending) LogicalPointerScreen = absolute;
            screen = LogicalPointerScreen;
            return fresh;
        }

        private static Vector2 ClampCursor(Vector2 p) => new Vector2(
            Mathf.Clamp(p.x, 0, Screen.width - 1), Mathf.Clamp(p.y, 0, Screen.height - 1));

        private void AdvancePointerHandoff(Vector2 absolute, Vector2 delta)
        {
            // On some devices the warp arrives as motion from the locked cursor.
            // Consume a matching absolute jump only once, without swallowing a drag.
            if ((previousHandoffAbsolute - pointerWarpTarget).sqrMagnitude > 2f
                && (absolute - pointerWarpTarget).sqrMagnitude <= 1f
                && (absolute - previousHandoffAbsolute - delta).sqrMagnitude < .0001f)
                delta = Vector2.zero;
            LogicalPointerScreen = ClampCursor(LogicalPointerScreen + delta);
            stationaryHandoffUpdates = delta.sqrMagnitude < .0001f
                && (absolute - previousHandoffAbsolute).sqrMagnitude < .0001f
                ? stationaryHandoffUpdates + 1 : 0;
            previousHandoffAbsolute = absolute;

            // A stationary lock-centre sample is not an acknowledgement. Allow
            // subpixel rounding only at rest, and retry a missed warp once.
            float distanceSquared = (absolute - LogicalPointerScreen).sqrMagnitude;
            if (distanceSquared >= .0001f)
            {
                if (stationaryHandoffUpdates < 2) return;
                if (distanceSquared > 2f)
                {
                    if (Time.unscaledTime - pointerHandoffStarted < .1f) return;
                    if (!retriedHandoff)
                    {
                        retriedHandoff = true;
                        WarpToLogicalPointer();
                        return;
                    }
                    // Never bind a held item to a stale cursor. If the OS denied
                    // the warp, release control once the player has put it down.
                    if (Held != null || HeldPart != null || HeldDispenser != null) return;
                }
            }
            MoveHeld(ScreenToWorld(LogicalPointerScreen));
            RebaseFollowPointer(absolute);
            CompletePointerHandoff();
        }

        private void RebaseFollowPointer(Vector2 nextScreen)
        {
            Vector2 previous = ScreenToWorld(LogicalPointerScreen);
            Vector2 next = ScreenToWorld(nextScreen);
            if (Returning) returnStartPointer += next - previous;
            else if (Held != null && !Rotating)
            {
                Held.ApplyHeldPose();
                grabLocal = Held.WorldToLocal(next);
            }
            else if (HeldPart != null) HeldPart.RebasePointer(next);
            else if (HeldDispenser != null) HeldDispenser.RebasePointer(next);
            LogicalPointerScreen = nextScreen;
            lastPointer = next;
        }

        private bool CanCapturePointer() => !requirePointerRelease && (Application.isBatchMode
            || (Application.isFocused && Cursor.lockState == CursorLockMode.None));

        private void CapturePointer(Mouse mouse)
        {
            // Immediate re-grabs reuse cursor ownership without briefly showing a
            // stale OS pointer or overwriting its original visibility setting.
            PointerHandoffPending = false;
            capturedMouse = mouse;
            PointerCaptured = true;
            LogicalPointerScreen = WorldToScreen(RotationPointerWorld);
            if (Application.isBatchMode) return;
            if (!nativeCursorOwned)
            {
                previousCursorLock = Cursor.lockState;
                previousCursorVisible = Cursor.visible;
            }
            nativeCursorOwned = true;
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void BeginPointerHandoff(Vector2 worldPointer)
        {
            if (!PointerCaptured) return; // Direct simulation APIs do not manipulate the OS cursor.
            PointerCaptured = false;
            PointerHandoffPending = true;
            LogicalPointerScreen = ClampCursor(WorldToScreen(worldPointer));
            retriedHandoff = false;
            previousHandoffAbsolute = capturedMouse != null ? capturedMouse.position.ReadValue() : LogicalPointerScreen;
            if (nativeCursorOwned) Cursor.lockState = previousCursorLock;
            WarpToLogicalPointer();
        }

        private void WarpToLogicalPointer()
        {
            pointerHandoffStarted = Time.unscaledTime;
            stationaryHandoffUpdates = 0;
            pointerWarpTarget = new Vector2(Mathf.Round(LogicalPointerScreen.x), Mathf.Round(LogicalPointerScreen.y));
            if (nativeCursorOwned && Application.isFocused && capturedMouse != null)
                capturedMouse.WarpCursorPosition(pointerWarpTarget);
        }

        private bool PointerCaptureLost(Mouse mouse)
        {
            if (!PointerCaptured && !PointerHandoffPending) return false;
            return mouse != capturedMouse
                || (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                || (nativeCursorOwned && (!Application.isFocused
                    || (PointerCaptured && Cursor.lockState != CursorLockMode.Locked)));
        }

        private void CancelPointerCapture()
        {
            requirePointerRelease |= PointerCaptured || PointerHandoffPending || Rotating || HeldDispenser != null
                || (Held != null && Held.SpoonContactEnabled);
            Held?.SetSpoonContactEnabled(false);
            spoonContactMouse = null;
            RetractHeldDispenser();
            bool rotating = Rotating;
            Vector2 pivot = rotating ? RotationPointerWorld : lastPointer;
            ReleasePointer(); // Focus loss/Escape never warps into another application.
            if (rotating) EndRotation(pivot);
            if (inputCamera != null) LogicalPointerScreen = WorldToScreen(pivot);
            rebasePointerOnResume = true;
        }

        private void CompletePointerHandoff()
        {
            PointerHandoffPending = false;
            if (!nativeCursorOwned) return;
            Cursor.lockState = previousCursorLock;
            Cursor.visible = previousCursorVisible;
            nativeCursorOwned = false;
        }

        private void ReleasePointer()
        {
            PointerCaptured = false;
            CompletePointerHandoff();
            capturedMouse = null;
        }

        public bool IsPointerBlocked(Vector2 screen, System.Func<GameObject, bool> ignoreHit = null)
        {
            if (IsScreenPointValid != null && !IsScreenPointValid(screen)) return true;
            if (pointerBlockRect.Contains(new Vector2(screen.x, Screen.height - screen.y))) return true;
            if (world != null && world.Cocktails != null && world.Cocktails.BlocksPointer(screen)) return true;
            EventSystem system = EventSystem.current;
            if (system == null) return false;
            if (pointerEvent == null || pointerEventSystem != system)
            {
                pointerEventSystem = system;
                pointerEvent = new PointerEventData(system);
            }
            pointerEvent.Reset();
            pointerEvent.position = screen;
            pointerHits.Clear();
            system.RaycastAll(pointerEvent, pointerHits);
            foreach (var hit in pointerHits)
                if (hit.gameObject != null && (ignoreHit == null || !ignoreHit(hit.gameObject))
                    && (IgnoreUiHit == null || !IgnoreUiHit(hit.gameObject))) return true;
            return false;
        }

#if UNITY_EDITOR
        public string DescribePointerBlockers(Vector2 screen)
        {
            bool blocked = IsPointerBlocked(screen);
            var detail = new System.Text.StringBuilder($"blocked={blocked}, screen={screen}, valid={IsScreenPointValid?.Invoke(screen)}");
            foreach (var hit in pointerHits)
            {
                if (hit.gameObject == null) continue;
                string path = hit.gameObject.name;
                for (Transform parent = hit.gameObject.transform.parent; parent != null; parent = parent.parent)
                    path = parent.name + "/" + path;
                detail.Append($"\n{path}, ignored={IgnoreUiHit?.Invoke(hit.gameObject)}");
            }
            return detail.ToString();
        }
#endif

        private void OnGUI()
        {
            if ((!PointerCaptured && !PointerHandoffPending) || inputCamera == null
                || (!Application.isBatchMode && !Application.isFocused)) return;
            if (pointerTexture == null) CreatePointerTexture();
            Vector2 screen = DisplayedPointerScreen;
            int depth = GUI.depth;
            Color color = GUI.color;
            GUI.depth = -10000;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(screen.x, Screen.height - screen.y, pointerTexture.width, pointerTexture.height), pointerTexture);
            GUI.color = color;
            GUI.depth = depth;
        }

        private void CreatePointerTexture()
        {
            // Software arrow hotspot is its top-left tip, exactly at the rendered pivot.
            string[] rows = { "#", "##", "#.#", "#..#", "#...#", "#....#", "#.....#", "#......#",
                "#.......#", "#........#", "#.........#", "#..........#", "#......#####", "#...#..#",
                "#..##..#", "#.#  #..#", "##   #..#", "#     #..#", "      #..#", "       ##" };
            pointerTexture = new Texture2D(12, rows.Length, TextureFormat.RGBA32, false)
                { name = "Fluid rotation pointer", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
            Color32[] pixels = new Color32[12 * rows.Length];
            for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
                pixels[(rows.Length - 1 - y) * 12 + x] = rows[y][x] == '#'
                    ? new Color32(0, 0, 0, 255) : rows[y][x] == '.' ? new Color32(255, 255, 255, 255) : new Color32();
            pointerTexture.SetPixels32(pixels);
            pointerTexture.Apply(false, true);
        }

        private void OnDestroy()
        {
            ReleasePointer();
            if (pointerTexture != null) Destroy(pointerTexture);
        }
    }
}
