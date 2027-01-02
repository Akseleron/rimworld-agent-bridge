using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using UnityEngine;
using Verse;

namespace AgentBridge
{
    internal static class StatusOverlay
    {
        private static readonly Color amber = new Color(1f, 0.76f, 0.32f);
        private static readonly List<int> icons = new List<int>(4);
        private static float refreshAt, avoidTop;
        private static string details = "", taskText = "", errorText = "";
        private static bool taskRunning, taskAnimating, taskFailed, dragging;
        private static DateTime acknowledged = DateTime.MinValue;
        private static Vector2 dragOffset;
        private static int originalPosition;
        private static float originalX, originalY;
        private static bool originalShowOverlay;
        internal static bool Moving;
        internal static Rect Bounds { get; private set; }
        internal static string Details => details;

        internal static string PositionLabel(int position) => (position switch {
            1 => "AB_PositionTopLeft", 2 => "AB_PositionBottomRight", 3 => "AB_PositionBottomLeft",
            4 => "AB_PositionCustom", _ => "AB_PositionTopRight" }).Translate();
        internal static string RecorderLabel() => (TpsRecorder.State switch {
            "recording" => "AB_TpsRecording", "paused" => "AB_TpsPaused", "external" => "AB_TpsExternal",
            "waiting" => "AB_TpsWaiting", "stopping" => "AB_TpsStopping", "error" => "AB_TpsError", _ => "AB_TpsOff"
        }).Translate();
        private static string StateLabel(string state) => (state switch {
            "running" => "AB_TaskRunning", "waiting-confirmation" => "AB_TaskConfirmation", "completed" => "AB_TaskCompleted",
            "timed-out" => "AB_TaskTimeout", "cancelled" => "AB_TaskCancelled", _ => "AB_TaskError"
        }).Translate();

        private static void Refresh()
        {
            icons.Clear(); taskRunning = false; taskAnimating = false; taskFailed = false; taskText = ""; errorText = "";
            DateTime now = DateTime.UtcNow;
            var sb = new StringBuilder("Agent Bridge\n");
            var active = Operations.Entries.Where(e => e.state == "running" || e.state == "waiting-confirmation").ToList();
            if (active.Count > 0)
            {
                taskRunning = true; icons.Add(0);
                taskAnimating = active.Any(e => e.state == "running");
                foreach (var entry in active.Take(8))
                    sb.AppendLine("AB_TaskLine".Translate(entry.id, entry.command, StateLabel(entry.state), (int)(now - entry.started).TotalSeconds));
                taskText = "AB_TaskCount".Translate(active.Count);
                sb.AppendLine(taskText);
            }
            else
            {
                for (int i = Bridge.RecentLog.Count - 1; i >= 0; i--)
                {
                    var last = Bridge.RecentLog[i];
                    if (last.Agent == "tps-session-collector" || last.Command == "tps" || last.Command == "status-ui") continue;
                    if ((DateTime.Now - last.Time).TotalSeconds < 6)
                    {
                    string state = last.Operation?.state ?? (last.Ok ? "completed" : "error");
                    icons.Add(0); taskFailed = state != "completed";
                        taskText = "AB_Overlay".Translate(last.Agent, last.Command);
                    sb.AppendLine(taskText + " — " + StateLabel(state));
                    }
                    break;
                }
            }
            if (Profiler.Active)
            {
                icons.Add(1);
                sb.AppendLine("AB_StatusProfile".Translate((int)(Profiler.Progress * 100), (int)Profiler.ElapsedSeconds));
                sb.AppendLine("AB_IndicatorProfile".Translate());
            }
            bool recording = Bridge.Settings.tpsCollect || TpsRecorder.ExternalActive;
            if (recording || TpsRecorder.State == "error")
            {
                icons.Add(2); sb.AppendLine(RecorderLabel());
                if (TpsRecorder.LastTps is double tps) sb.AppendLine("AB_TpsValue".Translate(tps.ToString("0.0")));
                sb.AppendLine("AB_TpsLocal".Translate());
            }
            for (int i = Bridge.RecentLog.Count - 1; i >= 0; i--)
            {
                var entry = Bridge.RecentLog[i];
                if (entry.Ok || entry.Time <= acknowledged) continue;
                errorText = "AB_StatusRequestError".Translate(entry.Command, entry.Error ?? "");
                icons.Add(3); sb.AppendLine(errorText); break;
            }
            if (Moving) sb.AppendLine("AB_StatusMoveTip".Translate());
            if (icons.Count == 0 && Moving) icons.Add(0);
            sb.AppendLine("AB_StatusClick".Translate());
            details = sb.ToString();
            avoidTop = 8;
            if (Current.ProgramState == ProgramState.Playing && Find.PlaySettings.showColonistBar)
            {
                var bar = Find.ColonistBar;
                foreach (Vector2 point in bar.DrawLocs)
                    if (point.x < UI.screenWidth && point.x + bar.Size.x > UI.screenWidth - 160)
                        avoidTop = Math.Max(avoidTop, point.y + bar.Size.y + 12);
            }
        }

        internal static void Draw()
        {
            var settings = Bridge.Settings;
            if (!settings.showOverlay && !Moving) return;
            if (!settings.compactOverlay && !Moving) { LegacyOverlay.Draw(); return; }
            if (Time.realtimeSinceStartup >= refreshAt)
            { refreshAt = Time.realtimeSinceStartup + 0.5f; Refresh(); }
            if (icons.Count == 0) return;
            var geometry = StatusGeometry.Place(UI.screenWidth, UI.screenHeight, icons.Count * 34 + 4, 36,
                settings.overlayPosition, settings.overlayX, settings.overlayY);
            var box = new Rect(geometry.x, geometry.y, geometry.width, geometry.height);
            if (settings.overlayPosition == 0) box.y = Mathf.Min(Math.Max(box.y, avoidTop), Math.Max(0, UI.screenHeight - box.height));
            Bounds = box;
            bool covered = false;
            var windows = Find.WindowStack.Windows;
            for (int i = 0; i < windows.Count; i++)
                if (!(windows[i] is ImmediateWindow) && windows[i].windowRect.Overlaps(box)) { covered = true; break; }
            if (covered && !Moving) return;
            TooltipHandler.TipRegion(box, details);
            if (Moving)
            {
                var ev = Event.current;
                if (ev.type == EventType.MouseDown && ev.button == 0 && box.Contains(ev.mousePosition))
                { dragging = true; dragOffset = ev.mousePosition - box.position; ev.Use(); }
                if (dragging && ev.type == EventType.MouseDrag)
                {
                    var position = ev.mousePosition - dragOffset;
                    settings.overlayPosition = 4;
                    settings.overlayX = Mathf.Clamp01(position.x / Math.Max(1, UI.screenWidth - box.width - 8));
                    settings.overlayY = Mathf.Clamp01(position.y / Math.Max(1, UI.screenHeight - box.height - 8));
                    ev.Use();
                }
                if (dragging && ev.type == EventType.MouseUp)
                { dragging = false; Moving = false; settings.Write(); ev.Use(); }
                if (ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape)
                {
                    settings.overlayPosition = originalPosition; settings.overlayX = originalX; settings.overlayY = originalY;
                    settings.showOverlay = originalShowOverlay;
                    Moving = false; dragging = false; refreshAt = 0; ev.Use();
                }
            }
            else if (Widgets.ButtonInvisible(box)) Find.WindowStack.Add(new StatusWindow());
            if (Event.current.type != EventType.Repaint) return;
            var previousColor = GUI.color;
            if (Moving) Widgets.DrawBox(box);
            for (int i = 0; i < icons.Count; i++) DrawIcon(new Rect(box.x + 2 + 34 * i, box.y + 2, 32, 32), icons[i]);
            GUI.color = previousColor;
        }

        private static void DrawIcon(Rect box, int kind)
        {
            bool busy = kind == 0 && taskAnimating || kind == 1 && Profiler.Active;
            int variant = kind == 0 ? taskRunning ? 0 : taskFailed ? 2 : 1 : kind == 1 ? 3 : kind == 2 ? 4 : 5;
            if (kind == 2 && TpsRecorder.State == "error") variant = 5;
            StatusIcons.Draw(box, variant, busy ? (int)(Time.realtimeSinceStartup * 2) % 8 : 8);
            if (kind == 1) Widgets.DrawBoxSolid(new Rect(box.x + 3, box.yMax - 2, (box.width - 6) * (float)Profiler.Progress, 2), amber);
        }

        internal static void BeginMoving()
        {
            if (Moving) return;
            var s = Bridge.Settings;
            originalPosition = s.overlayPosition; originalX = s.overlayX; originalY = s.overlayY;
            originalShowOverlay = s.showOverlay;
            Moving = true; dragging = false; s.showOverlay = true; refreshAt = 0;
        }

        internal static void AcknowledgeErrors() { acknowledged = DateTime.Now; refreshAt = 0; }
        internal static object Snapshot() => new { compact = Bridge.Settings.compactOverlay, visible = icons.Count > 0 && Bridge.Settings.showOverlay,
            moving = Moving, position = Bridge.Settings.overlayPosition, x = Bounds.x, y = Bounds.y, width = Bounds.width, height = Bounds.height,
            tasksRunning = taskRunning, profiling = Profiler.Active, recording = TpsRecorder.State, refreshSeconds = 0.5,
            evidence = "cached state; native rendering and TPS overhead require measurement in game" };
    }

    internal sealed class StatusWindow : Window
    {
        private Vector2 scroll;
        public override Vector2 InitialSize => new Vector2(460, 420);
        internal StatusWindow() { doCloseX = true; draggable = true; forcePause = false; absorbInputAroundWindow = false; }
        public override void DoWindowContents(Rect rect)
        {
            Text.Font = GameFont.Small;
            var top = new Rect(0, 0, rect.width, rect.height - 108);
            string details = StatusOverlay.Details;
            var content = new Rect(0, 0, top.width - 20, Math.Max(top.height, Text.CalcHeight(details, top.width - 20)));
            Widgets.BeginScrollView(top, ref scroll, content); Widgets.Label(content, details); Widgets.EndScrollView();
            var s = Bridge.Settings;
            bool collect = s.tpsCollect;
            Widgets.CheckboxLabeled(new Rect(0, rect.height - 98, rect.width, 26), "AB_TpsEnable".Translate(), ref collect);
            if (collect != s.tpsCollect) { s.tpsCollect = collect; s.tpsMigrationChecked = true; s.Write(); }
            if (Widgets.ButtonText(new Rect(0, rect.height - 64, rect.width / 2 - 4, 28), "AB_StatusAcknowledge".Translate())) StatusOverlay.AcknowledgeErrors();
            if (Widgets.ButtonText(new Rect(rect.width / 2 + 4, rect.height - 64, rect.width / 2 - 4, 28), "AB_StatusMove".Translate()))
            { StatusOverlay.BeginMoving(); Close(); }
            if (Profiler.Active && Widgets.ButtonText(new Rect(0, rect.height - 30, rect.width, 28), "AB_StatusStopProfile".Translate())) Profiler.Stop("stopped");
        }
    }
}
