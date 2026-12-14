using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AgentBridge.ActivityUi;

[StaticConstructorOnStartup]
public static class Indicator
{
    public const string Owner = "akseleron.agentbridge.activity-indicator";
    private static Type bridge;
    private static FieldInfo recent, clients, profileActive, showOverlay;
    private static PropertyInfo settings;
    private static FieldInfo clientSeen, entryTime, entryOk;
    private static float nextRefresh;
    private static bool visible, recording, profiling, failed;
    private static string tooltip = "";
    public static Rect Bounds => new Rect(UI.screenWidth - 42f, 8f, 32f, 32f);

    static Indicator() { Install(); }

    public static void Install()
    {
        bridge = AccessTools.TypeByName("AgentBridge.Bridge");
        var overlay = AccessTools.TypeByName("AgentBridge.Overlay");
        if (bridge == null || overlay == null) return;
        recent = AccessTools.Field(bridge, "RecentLog");
        clients = AccessTools.Field(bridge, "Clients");
        settings = AccessTools.Property(bridge, "Settings");
        showOverlay = AccessTools.Field(settings.PropertyType, "showOverlay");
        profileActive = AccessTools.Field(AccessTools.TypeByName("AgentBridge.Profiler"), "Active");
        clientSeen = AccessTools.Field(AccessTools.TypeByName("AgentBridge.ClientInfo"), "LastSeen");
        var entry = AccessTools.TypeByName("AgentBridge.LogEntry");
        entryTime = AccessTools.Field(entry, "Time");
        entryOk = AccessTools.Field(entry, "Ok");
        var method = AccessTools.Method(overlay, "Draw");
        if (Harmony.GetPatchInfo(method)?.Owners.Contains(Owner) == true) return;
        new Harmony(Owner).Patch(method, prefix: new HarmonyMethod(typeof(Indicator), nameof(Draw)));
    }

    private static string Tr(string key, string english, string russian)
    {
        if (key.CanTranslate()) return key.Translate();
        return LanguageDatabase.activeLanguage?.folderName.StartsWith("Russian", StringComparison.OrdinalIgnoreCase) == true
            ? russian : english;
    }

    private static void Refresh()
    {
        recording = false;
        var now = DateTime.Now;
        if (clients.GetValue(null) is IDictionary dict && dict.Contains("tps-session-collector"))
            recording = (now - (DateTime)clientSeen.GetValue(dict["tps-session-collector"])).TotalSeconds < 20;
        profiling = profileActive != null && (bool)profileActive.GetValue(null);
        bool active = false;
        failed = false;
        if (recent.GetValue(null) is IList list && list.Count > 0)
        {
            var last = list[list.Count - 1];
            active = (now - (DateTime)entryTime.GetValue(last)).TotalSeconds < 6;
            failed = active && !(bool)entryOk.GetValue(last);
        }
        visible = recording || profiling || active;
        tooltip = recording || profiling
            ? Tr("AB_IndicatorRecording", "Diagnostics recording\nTPS, tick time and errors are being collected.", "Сбор диагностики\nЗаписываются TPS, время тика и ошибки.")
            : Tr("AB_IndicatorActivity", "Agent Bridge activity", "Активность Agent Bridge");
        if (profiling) tooltip += "\n" + Tr("AB_IndicatorProfile", "Detailed profiling is active; it may temporarily affect TPS.", "Идёт подробный замер; он может временно влиять на TPS.");
        else if (recording && Find.TickManager?.Paused == true)
            tooltip += "\n" + Tr("AB_IndicatorPaused", "Game paused: logs continue; TPS measurements wait.", "Игра на паузе: журнал записывается, замеры TPS ожидают.");
        if (failed) tooltip += "\n" + Tr("AB_IndicatorFailed", "The latest bridge request failed.", "Последний запрос к мосту завершился ошибкой.");
    }

    // Заменяем только старое уведомление. Команды, запись и разрешения моста не меняются.
    public static bool Draw()
    {
        if (!(bool)showOverlay.GetValue(settings.GetValue(null))) return false;
        if (Time.realtimeSinceStartup >= nextRefresh)
        {
            nextRefresh = Time.realtimeSinceStartup + 0.5f;
            Refresh();
        }
        if (!visible) return false;
        var box = Bounds;
        TooltipHandler.TipRegion(box, tooltip);
        if (Event.current.type != EventType.Repaint) return false;
        var center = box.center;
        var color = failed ? new Color(1f, 0.4f, 0.35f)
            : profiling ? new Color(1f, 0.76f, 0.32f) : new Color(0.45f, 0.86f, 0.93f);
        int phase = (int)(Time.realtimeSinceStartup * 9f) % 16;
        for (int i = 0; i < 16; i++)
        {
            float angle = i * Mathf.PI * 2f / 16f - Mathf.PI / 2f;
            var a = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 10f;
            var b = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 13f;
            Widgets.DrawLine(a, b, new Color(0f, 0f, 0f, 0.65f), 4f);
            var segment = color;
            segment.a = 0.18f + 0.82f * ((16 + i - phase) % 16) / 15f;
            Widgets.DrawLine(a, b, segment, 2f);
        }
        for (int i = 0; i < 3; i++)
        {
            var bar = new Rect(center.x - 5f + i * 4f, center.y + 4f - (3 + i * 3), 2f, 3 + i * 3);
            Widgets.DrawBoxSolid(bar.ExpandedBy(1f), new Color(0f, 0f, 0f, 0.65f));
            Widgets.DrawBoxSolid(bar, color);
        }
        return false;
    }

    public static object Status() => new { visible, recording, profiling, failed, tooltip,
        x = Bounds.x, y = Bounds.y, width = Bounds.width, height = Bounds.height };
}

public static class Script
{
    public static object Run() { Indicator.Install(); return "Activity indicator installed"; }
}
