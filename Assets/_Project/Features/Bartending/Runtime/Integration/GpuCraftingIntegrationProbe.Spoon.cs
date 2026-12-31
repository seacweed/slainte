#if UNITY_EDITOR
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private void CheckSpoonSpin(GpuCraftingSession session, Rect rect)
        {
            const string id = "tool_bar_spoon";
            var input = session.Rig.Interactor;
            Require(session.Supply.TryTakeTool(id, rect.center, out var reason), reason);
            var spoon = input.Held;
            var art = spoon.GetComponentInChildren<SpriteRenderer>();
            var spin = art.GetComponent<BarSpoonSpin>();
            Require(spin != null, "Cabinet spoon is missing its spin presentation.");
            var scale = spoon.transform.localScale;
            var tip = spoon.SpoonTipLocal;
            var material = art.sharedMaterial;
            (Sprite, Vector3, bool) View() => (art.sprite, art.transform.localScale, art.flipX);
            var idle = View();

            void Move(float x)
            {
                input.MoveHeld(rect.center + Vector2.right * x);
                var target = spoon.TargetPosition;
                spin.Tick(.1f);
                Require(spoon.TargetPosition == target && spoon.transform.localScale == scale
                    && spoon.SpoonTipLocal == tip && art.sharedMaterial == material
                    && art.transform.localScale.y == idle.Item2.y, "Spin changed the spoon pose, tip or mask material.");
            }

            Move(.04f);
            Require(View() == idle, "Moving without right click started the spin.");
            spoon.SetSpoonContactEnabled(true);
            spin.Tick(.1f);
            Require(View() == idle, "Right click without motion started the spin.");
            Move(.08f);
            var first = View();
            Move(.12f);
            var second = View();
            Move(.16f);
            var third = View();
            Require(first != idle && second != idle && third != idle && first != second && second != third && first != third,
                "Spoon does not have three distinct moving frames.");
            Move(.2f);
            Require(View() == first, "Spin did not loop.");
            spin.Tick(.001f);
            Require(View() == idle, "Stationary spoon did not immediately restore the idle sprite.");
            Move(.12f);
            Require(View() == first, "Restart skipped the first frame.");
            spoon.SetSpoonContactEnabled(false);
            Move(.08f);
            Require(View() == idle, "Right-click release did not stop the spin.");
            spoon.SetSpoonContactEnabled(true);
            Move(.04f);
            Require(session.Supply.TryReturnTool(out reason), reason);
            Require(View() == idle, "Stored spoon retained its spin pose.");
            Require(session.Supply.TryTakeTool(id, rect.center, out reason), reason);
            Require(input.Held == spoon && View() == idle, "Restored spoon changed its idle pose.");
            Require(session.Supply.TryReturnTool(out reason), reason);
            Checks.Add("Bar spoon: held right-drag only, three frames, immediate idle, restart, store/restore, unchanged pose and mask material");
        }
    }
}
#endif
