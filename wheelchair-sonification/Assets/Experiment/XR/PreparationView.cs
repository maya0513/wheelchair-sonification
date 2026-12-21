using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using WheelchairSonification.Runtime;

namespace WheelchairSonification.XR
{
    // Rendering and input only. The workflow owns instructions, decisions, and the available actions.
    public sealed class PreparationView : IDisposable
    {
        readonly FocusVisionRig rig;
        readonly ResearchVisitHost host;
        readonly RectTransform panel,
            footer;
        readonly TMP_Text title,
            instruction,
            detail,
            footerText,
            connection;
        readonly List<Button> buttons = new List<Button>();
        readonly List<Button> entries = new List<Button>();
        readonly Button cancel;
        readonly Dictionary<string, RectTransform> markers =
            new Dictionary<string, RectTransform>();
        string contentKey = "",
            localProblem = "";
        int localMessageRevision;
        double localMessageUntil;
        bool menuOpen = true,
            wasPanelVisible,
            awaitingStop;
        public TMP_Text Title => title;
        public bool PanelVisible => panel.gameObject.activeSelf;
        public bool LabelsVisible { get; private set; }
        public RectTransform Panel => panel;
        public RectTransform Footer => footer;

        public PreparationView(FocusVisionRig rig, ResearchVisitHost host, Transform parent)
        {
            this.rig = rig;
            this.host = host;
            panel = XrUi.Canvas("Preparation panel", parent, new Vector2(1000, 700));
            rig.WorldCanvas(
                panel,
                parent,
                Vector3.zero,
                new Vector2(1000, 700),
                2 * 1.4f * Mathf.Tan(18 * Mathf.Deg2Rad) / 1000
            );
            XrUi.Fill(panel, XrUi.Paper);
            title = XrUi.Text(panel, "Heading", "準備とチェック", 40, 4, 920, 86, 56);
            instruction = XrUi.Text(panel, "Instruction", "", 40, 222, 920, 144, 48);
            detail = XrUi.Text(panel, "Detail", "", 40, 370, 920, 108, 36);
            connection = XrUi.Text(panel, "Connection", "", 40, 644, 710, 50, 32);
            for (int i = 0; i < 5; i++)
            {
                int slot = i;
                int column = i % 3;
                float width = column == 0 ? 320 : 280;
                var b = Button(
                    panel,
                    "Preparation entry " + i,
                    column == 0 ? 40 : column == 1 ? 376 : 672,
                    i < 3 ? 96 : 158,
                    width,
                    56
                );
                b.GetComponentInChildren<TMP_Text>().fontSize = 34;
                b.GetComponentInChildren<TMP_Text>().rectTransform.anchoredPosition = new Vector2(
                    10,
                    0
                );
                b.GetComponentInChildren<TMP_Text>().rectTransform.sizeDelta = new Vector2(
                    width - 20,
                    56
                );
                b.onClick.AddListener(() => Send(host.Preparation.View.entries[slot].id));
                entries.Add(b);
            }
            for (int i = 0; i < 6; i++)
            {
                int slot = i;
                var b = Button(panel, "Action " + i, 40, 414, 920, 88);
                b.onClick.AddListener(() => RunAction(slot));
                buttons.Add(b);
            }
            cancel = Button(panel, "Cancel", 760, 644, 200, 50);
            cancel.GetComponentInChildren<TMP_Text>().fontSize = 32;
            cancel.GetComponentInChildren<TMP_Text>().text = "中断";
            cancel.onClick.AddListener(() => Send("cancel"));
            footer = XrUi.Canvas(
                "Movement instruction",
                rig.Camera.transform,
                new Vector2(1100, 175)
            );
            footer.localPosition = new Vector3(0, -Mathf.Tan(16 * Mathf.Deg2Rad) * 1.4f, 1.4f);
            footer.localScale = Vector3.one * .00065f;
            XrUi.Fill(footer, XrUi.Paper);
            footerText = XrUi.Text(footer, "Short instruction", "", 24, 10, 1052, 155, 48);
            Recenter();
        }

        static Button Button(
            RectTransform parent,
            string name,
            float x,
            float y,
            float width,
            float height
        )
        {
            var rect = XrUi.Rect(name, parent, x, y, width, height);
            var image = XrUi.Fill(rect, XrUi.Blue);
            image.raycastTarget = true;
            var b = rect.gameObject.AddComponent<Button>();
            b.targetGraphic = image;
            var colors = b.colors;
            colors.highlightedColor = new Color(.82f, .9f, 1);
            colors.pressedColor = new Color(.6f, .75f, 1);
            colors.fadeDuration = 0;
            b.colors = colors;
            var label = XrUi.Text(rect, "Label", "", 24, 0, width - 48, height, 44);
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            return b;
        }

        void RunAction(int index)
        {
            var actions = host.Preparation.View.actions;
            if (index >= actions.Length)
                return;
            if (actions[index].id == "alignDisplay")
            {
                AlignDisplay();
                return;
            }
            Send(actions[index].id);
        }

        void AlignDisplay()
        {
            var r = host.ExecuteLocal("alignDisplay");
            localProblem = r.ok ? "表示位置を合わせました" : r.message;
            localMessageRevision = host.Revision;
            localMessageUntil = Time.realtimeSinceStartupAsDouble + 3;
            contentKey = "";
        }

        void Send(string action, string value = "", int role = 0)
        {
            var result = host.ExecuteLocal("prep." + action, value, role);
            localProblem =
                result.ok ? ""
                : result.message.Length < 40 ? result.message
                : "操作できません。PCで理由を確認してください。";
            localMessageRevision = host.Revision;
            localMessageUntil = Time.realtimeSinceStartupAsDouble + 3;
            menuOpen = true;
        }

        public void Recenter()
        {
            var forward = rig.Camera.transform.forward.normalized;
            panel.position = rig.Camera.transform.position + forward * 1.4f + Vector3.down * .08f;
            panel.rotation = Quaternion.LookRotation(forward, Vector3.up);
        }

        public void Toggle()
        {
            if (host.Preparation.CanConfirmStopped)
            {
                Send("confirmStopped");
                menuOpen = true;
                Recenter();
                return;
            }
            if (host.Research.Active)
            {
                host.Suspend("hmd_menu_requested");
                menuOpen = true;
                return;
            }
            if (host.ExamplePresenting?.Invoke() == true || host.Preparation.Presenting)
            {
                host.StopPresentation?.Invoke();
                if (host.Preparation.Presenting)
                    Send("cancel");
                menuOpen = true;
                Recenter();
                return;
            }
            if (host.Preparation.IsFreeSession && host.Preparation.Active)
            {
                Send("cancel");
                menuOpen = true;
                return;
            }
            if (host.Preparation.Moving)
            {
                host.Preparation.Interrupt("操作メニューを開きました。安全に止まってください。");
                menuOpen = true;
                return;
            }
            if (host.Preparation.Stage == "Waiting")
            {
                Send("home");
                menuOpen = true;
                Recenter();
                return;
            }
            menuOpen = !menuOpen;
            if (menuOpen)
                Recenter();
        }

        public void Render(
            bool paired,
            string code,
            bool ready,
            bool connectionMismatch = false,
            bool searching = false,
            string connectionStatus = null
        )
        {
            RenderState(host.Preparation.View, paired, code, ready, host.Research.Active);
            // A failed hello replaces the pairing code at the bottom: the
            // code cannot be approved until hello gets through, and the
            // destination in the message is what separates the causes.
            bool failed =
                !paired
                && !connectionMismatch
                && !searching
                && connectionStatus != null
                && connectionStatus.Contains("確認できません");
            connection.fontSize = failed ? 26 : 32;
            if (!paired && connectionMismatch)
                connection.text = "PC側も同じ版へ更新してください";
            else if (!paired && searching)
                connection.text = "PCを探しています（番号 " + code + "）";
            else if (failed)
                connection.text = connectionStatus;
        }

        void RenderState(
            PreparationSnapshot state,
            bool paired,
            string code,
            bool ready,
            bool active
        )
        {
            if (
                host.Revision != localMessageRevision
                || Time.realtimeSinceStartupAsDouble >= localMessageUntil
            )
                localProblem = "";
            bool example = state.stage == "Visual" || state.stage == "Audio";
            bool waiting = state.stage == "Waiting";
            if (active || state.moving || state.canConfirmStopped)
                awaitingStop = true;
            if (!active && !state.moving && state.safeToShowPanel)
                awaitingStop = false;
            bool showPanel =
                ready
                && !active
                && !state.moving
                && !example
                && menuOpen
                && !waiting
                && !awaitingStop;
            cancel.gameObject.SetActive(state.active);
            cancel.GetComponentInChildren<TMP_Text>().text =
                state.mode == "free" ? "FB終了" : "中断";
            panel.gameObject.SetActive(showPanel);
            if (showPanel && !wasPanelVisible)
                Recenter();
            wasPanelVisible = showPanel;
            footer.gameObject.SetActive(
                !active
                    && !example
                    && state.stage != "Free"
                    && (state.moving || waiting || !ready || awaitingStop)
            );
            footerText.text =
                !ready ? "停止してお待ちください"
                : waiting ? "実施者の案内をお待ちください"
                : state.stage == "Countdown" ? state.instruction + "\n" + state.detail
                : state.instruction;
            if (!active && waiting && !paired)
                footerText.text = "PC接続の確認番号\n" + code;
            if (awaitingStop && !state.moving && !active)
                footerText.text = "安全に止まってお待ちください";
            if (state.canConfirmStopped)
                footerText.text = "安全に止まったらA／Xで\n準備画面へ戻れます";
            string key =
                state.title
                + "|"
                + state.stage
                + "|"
                + state.instruction
                + "|"
                + state.detail
                + "|"
                + state.problem
                + "|"
                + localProblem
                + "|"
                + string.Join("|", state.actions.Select(a => a.id + a.label + a.enabled + a.reason))
                + string.Join("|", state.entries.Select(a => a.enabled + a.reason));
            if (contentKey != key)
            {
                contentKey = key;
                title.text = state.title;
                instruction.text = state.instruction;
                instruction.fontSize =
                    state.instruction.Length > 38 ? 36
                    : state.instruction.Length > 19 ? 40
                    : 48;
                bool grid = state.actions.Length > 2;
                // A two-row grid leaves room below the text, so keep the
                // instruction and detail at full height there; only the
                // three-row menu needs the compact text area.
                bool compact = grid && state.actions.Length > 4;
                instruction.rectTransform.anchoredPosition = new Vector2(40, -222);
                instruction.rectTransform.sizeDelta = new Vector2(920, compact ? 72 : 144);
                detail.rectTransform.anchoredPosition = new Vector2(40, compact ? -298 : -370);
                detail.rectTransform.sizeDelta = new Vector2(920, compact ? 54 : 108);
                detail.text =
                    !string.IsNullOrEmpty(state.problem) && state.stage != "Paused" ? state.problem
                    : !string.IsNullOrEmpty(localProblem) ? localProblem
                    : state.detail;
                for (int i = 0; i < buttons.Count; i++)
                {
                    buttons[i].gameObject.SetActive(i < state.actions.Length);
                    if (i < state.actions.Length)
                    {
                        var rect = (RectTransform)buttons[i].transform;
                        rect.anchoredPosition = grid
                            ? new Vector2(
                                40 + i % 2 * 476,
                                -((compact ? 360 : 486) + i / 2 * 80)
                            )
                            : new Vector2(40, -(486 + i * 80));
                        rect.sizeDelta = new Vector2(grid ? 444 : 920, 72);
                        var labelRect = buttons[i].GetComponentInChildren<TMP_Text>().rectTransform;
                        labelRect.sizeDelta = new Vector2((grid ? 444 : 920) - 48, 72);
                        buttons[i].GetComponentInChildren<TMP_Text>().text = state.actions[i].label;
                        buttons[i].targetGraphic.color =
                            i == 0 ? XrUi.Blue : new Color(.9f, .93f, .97f);
                        buttons[i].GetComponentInChildren<TMP_Text>().color =
                            i == 0 ? Color.white : XrUi.Ink;
                    }
                }
            }
            connection.text = paired ? "PCに接続済み" : "PC番号 " + code;
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = state.entries[i];
                var label = entries[i].GetComponentInChildren<TMP_Text>();
                label.text = entry.label;
                entries[i].interactable = ready && !active && entry.enabled;
            }
            for (int i = 0; i < buttons.Count && i < state.actions.Length; i++)
                buttons[i].interactable = ready && state.actions[i].enabled;
            string unavailable = state.actions.FirstOrDefault(a => !a.enabled)?.reason;
            if (
                string.IsNullOrEmpty(unavailable)
                && (state.stage == "Home" || state.stage == "Result")
            )
                unavailable = state.entries.FirstOrDefault(a => !a.enabled)?.reason;
            if (!string.IsNullOrEmpty(unavailable))
                detail.text = unavailable;
            LabelsVisible =
                !active && state.showLabels && !state.moving && menuOpen && !awaitingStop;
            RenderMarkers(state, LabelsVisible);
            rig.UpdatePointers(showPanel || LabelsVisible);
        }

        void RenderMarkers(PreparationSnapshot state, bool visible)
        {
            foreach (var old in markers.Values)
                old.gameObject.SetActive(false);
            if (!visible || host.Research.Frame == null)
                return;
            foreach (var p in host.Research.Frame.poses.Where(p => p.valid))
            {
                if (!markers.TryGetValue(p.key, out var marker))
                {
                    marker = XrUi.Canvas(
                        "Tracker marker",
                        rig.TrackingOrigin,
                        new Vector2(260, 110)
                    );
                    rig.WorldCanvas(
                        marker,
                        rig.TrackingOrigin,
                        Vector3.zero,
                        new Vector2(260, 110),
                        .0007f
                    );
                    var b = Button(marker, "Select tracker", 0, 0, 260, 110);
                    b.GetComponentInChildren<TMP_Text>().fontSize = 48;
                    string key = p.key;
                    b.onClick.AddListener(() =>
                    {
                        if (host.Preparation.Stage == "Manual")
                            Send("select", key, host.Preparation.ManualRole);
                    });
                    markers.Add(p.key, marker);
                }
                marker.gameObject.SetActive(true);
                var position = rig.TrackingOrigin.TransformPoint(p.position);
                var to = position - rig.Camera.transform.position;
                // Keep readable labels at least 1 m away, along the actual object's line of sight.
                marker.position =
                    rig.Camera.transform.position + to.normalized * Mathf.Max(1, to.magnitude);
                marker.rotation = Quaternion.LookRotation(
                    marker.position - rig.Camera.transform.position,
                    Vector3.up
                );
                marker.localScale = Vector3.one * Mathf.Max(1, to.magnitude) * .0007f;
                int role = Array.IndexOf(state.proposedBindings, p.key);
                int index = Array.IndexOf(
                    host.Research.Frame.poses.Select(x => x.key)
                        .OrderBy(x => x, StringComparer.Ordinal)
                        .ToArray(),
                    p.key
                );
                string label =
                    role >= 0
                        ? new[] { "左手首", "右手首", "左車輪", "右車輪", "車体" }[role]
                        : "機器 " + (char)('A' + index);
                marker.GetComponentInChildren<TMP_Text>().text = label;
            }
        }

        public void HideForPresentation()
        {
            panel.gameObject.SetActive(false);
            footer.gameObject.SetActive(false);
            foreach (var marker in markers.Values)
                marker.gameObject.SetActive(false);
            rig.UpdatePointers(false);
            wasPanelVisible = false;
        }

        public void ShowPreview(PreparationSnapshot state)
        {
            menuOpen = true;
            contentKey = ""; // Participant-only fixtures can clear the heading between snapshots.
            RenderState(state, false, "123456", true, false);
        }

        public void Dispose()
        {
            UnityEngine.Object.Destroy(panel.gameObject);
            UnityEngine.Object.Destroy(footer.gameObject);
            foreach (var marker in markers.Values)
                UnityEngine.Object.Destroy(marker.gameObject);
        }
    }
}
