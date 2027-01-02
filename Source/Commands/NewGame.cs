using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AgentBridge
{
    /// <summary>New colony through the real main-menu pages (scenario → storyteller → world → ideoligion → landing
    /// site → colonists). Each page keeps its own validation; the agent only fills choices and presses Next.</summary>
    internal static class NewGame
    {
        private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static Page? Top => Find.WindowStack.Windows.OfType<Page>().LastOrDefault();
        private static object? F(object o, string name) => o.GetType().GetField(name, Inst)?.GetValue(o);
        private static void SetF(object o, string name, object? v) => (o.GetType().GetField(name, Inst) ?? throw new CommandError("field " + name + " missing on " + o.GetType().Name)).SetValue(o, v);
        // CanDoNext может выбрать клетку, применить идеологию или создать игру. Вызываем его только в Press.
        private static bool? SafeCanNext(Page p) => p switch
        {
            Page_SelectScenario => TutorSystem.TutorialMode ? null : F(p, "curScen") is Scenario,
            Page_SelectStoryteller => TutorSystem.TutorialMode ? null : MessageBox == null && ReadStoryteller(p).CanNext,
            Page_SelectStartingSite _ when !Find.WorldInterface.SelectedTile.Valid => false,
            _ => null
        };
        private static bool CanNext(Page p) => (bool)p.GetType().GetMethod("CanDoNext", Inst, null, Type.EmptyTypes, null)!.Invoke(p, null);

        /// <summary>Presses Next like the button: CanDoNext then DoNext. The world page does its work inside
        /// CanDoNext (generation, then it opens the next page itself) and reports false.</summary>
        private static bool Press(Page p)
        {
            // В Dev Mode ваниль подставила бы недостающие значения за игрока.
            if (p is Page_SelectStoryteller && !ReadStoryteller(p).CanNext) return false;
            bool ok = CanNext(p);
            if (p is Page_CreateWorldParams) return true;
            if (ok) DoNext(p);
            return ok;
        }

        /// <summary>Language-independent scenario id: the ScenarioDef defName for built-in ones, else the file name.</summary>
        private static string ScenarioId(Scenario s) => DefDatabase<ScenarioDef>.AllDefs.FirstOrDefault(d => d.scenario == s)?.defName ?? s.fileName ?? s.name;
        private static void DoNext(Page p) => p.GetType().GetMethod("DoNext", Inst, null, Type.EmptyTypes, null)!.Invoke(p, null);

        private static StorytellerSetup ReadStoryteller(Page p)
        {
            var init = Current.ProgramState == ProgramState.Entry ? Find.GameInitData : null;
            return new StorytellerSetup(
                F(p, "storyteller") is StorytellerDef { listVisible: true } st ? st.defName : null,
                (F(p, "difficulty") as DifficultyDef)?.defName,
                init is { permadeathChosen: true } ? init.permadeath : null);
        }

        private static object StorytellerOptions(Page p)
        {
            var current = ReadStoryteller(p);
            return new
            {
                storytellers = DefDatabase<StorytellerDef>.AllDefs.Where(d => d.listVisible).Select(d => d.defName).ToList(),
                difficulties = DefDatabase<DifficultyDef>.AllDefs.Select(d => d.defName).ToList(),
                saveModes = StorytellerSetup.SaveModes,
                storyteller = current.Storyteller, difficulty = current.Difficulty, saveMode = current.SaveMode,
                missing = current.Missing()
            };
        }

        private static void SetStoryteller(Page p, StorytellerSetup choices)
        {
            if (Current.ProgramState != ProgramState.Entry || Find.GameInitData is not GameInitData init)
                throw new CommandError("storyteller setup requires a new colony");
            if (MessageBox != null) throw new CommandError("answer the open prompt before changing storyteller settings");
            var st = choices.Storyteller != null ? G.Def<StorytellerDef>(choices.Storyteller) : F(p, "storyteller") as StorytellerDef;
            if (st == null || !st.listVisible) throw new CommandError("choose a visible storyteller from page");
            var difficulty = choices.Difficulty == null ? null : G.Def<DifficultyDef>(choices.Difficulty);
            if (difficulty != null)
            {
                var values = F(p, "difficultyValues") as Difficulty ?? throw new CommandError("difficulty settings unavailable");
                if (!difficulty.isCustom) values.CopyFrom(difficulty);
                else if (!ReferenceEquals(F(p, "difficulty"), difficulty)) values.CopyFrom(DifficultyDefOf.Rough);
                SetF(p, "difficulty", difficulty);
            }
            if (choices.Storyteller != null) SetF(p, "storyteller", st);
            choices.ApplySaveMode(ref init.permadeathChosen, ref init.permadeath);
        }

        private static object Describe(Page p)
        {
            object? options = p switch
            {
                // Обновление списка через ScenarioLister может сменить выбранный сценарий на открытой странице.
                Page_SelectScenario _ => DefDatabase<ScenarioDef>.AllDefs.Select(d => d.scenario)
                    .Concat(ScenarioFiles.AllScenariosLocal).Concat(ScenarioFiles.AllScenariosWorkshop)
                    .Where(s => s.showInUI).Select(s => ScenarioId(s) + " — " + s.name).ToList(),
                Page_SelectStoryteller _ => StorytellerOptions(p),
                Page_CreateWorldParams _ => new { seed = F(p, "seedString"), coverage = F(p, "planetCoverage") },
                Page_SelectStartingSite _ => new { selectedTile = (int)Find.WorldInterface.SelectedTile, hint = "page-set site=random or tile=N" },
                Page_ConfigureStartingPawns _ => Find.GameInitData.startingAndOptionalPawns.Take(Find.GameInitData.startingPawnCount).Select(x => new { id = x.ThingID, name = x.LabelShortCap, age = x.ageTracker.AgeBiologicalYears, incapable = x.CombinedDisabledWorkTags.ToString(), skills = x.skills.skills.Where(s => s.Level >= 6).ToDictionary(s => s.def.defName, s => s.Level) }).ToList(),
                _ => null,
            };
            return new { page = p.GetType().Name, title = p.PageTitle, canNext = SafeCanNext(p), options };
        }

        [Command("page", Access.Read, "current new-game page with its choices (open one with newgame-open)")]
        private static object PageCmd(Args a) => Top is Page p ? Describe(p) : throw new CommandError("no setup page open");

        [Command("newgame-open", Access.Act, "open the New colony pages from the main menu")]
        private static object Open(Args a)
        {
            if (Current.ProgramState != ProgramState.Entry) throw new CommandError("only from the main menu (main-menu first)");
            Find.WindowStack.Add(new Page_SelectScenario());
            return Describe(Top!);
        }

        [Command("page-set", Access.Act, "fill the current page {scenario | storyteller,difficulty,saveMode: reload|commitment | seed,coverage | ideo: classic|preset | site: random | tile | reroll: pawnIndex}")]
        internal static object PageSet(Args a)
        {
            var p = Top ?? throw new CommandError("no setup page open");
            if (p is Page_SelectStoryteller) SetStoryteller(p, StorytellerSetup.Parse(a.Raw));
            else
            {
                if (a.Raw.ContainsKey("saveMode")) throw new CommandError("saveMode requires Page_SelectStoryteller");
                SetOtherPage(p, a);
            }
            return Describe(p);
        }

        private static void SetOtherPage(Page p, Args a)
        {
            switch (p)
            {
                case Page_SelectScenario _ when a.Str("scenario") is string sc:
                    SetF(p, "curScen", ScenarioLister.AllScenarios().FirstOrDefault(s => ScenarioId(s).Equals(sc, StringComparison.OrdinalIgnoreCase))
                        ?? ScenarioLister.AllScenarios().FirstOrDefault(s => s.name.Equals(sc, StringComparison.OrdinalIgnoreCase) || s.name.Has(sc)) ?? throw new CommandError("no scenario " + sc + "; see page"));
                    break;
                case Page_CreateWorldParams _:
                    if (a.Str("seed") is string seed) SetF(p, "seedString", seed);
                    if (a.Has("coverage")) SetF(p, "planetCoverage", a.Float("coverage", 0.3f));
                    break;
                case Page_SelectStartingSite _:
                    PlanetTile tile = a.Str("site") == "random" || !a.Has("tile") ? TileFinder.RandomStartingTile() : new PlanetTile(a.Int("tile", 0), Find.WorldGrid.Surface);
                    Find.WorldInterface.SelectedTile = tile;
                    break;
                case Page_ConfigureStartingPawns _ when a.Has("reroll"):
                    var pawn = Find.GameInitData.startingAndOptionalPawns[a.Int("reroll", 0)];
                    StartingPawnUtility.RandomizePawn(Find.GameInitData.startingAndOptionalPawns.IndexOf(pawn));
                    break;
                default:
                    if (p.GetType().Name == "Page_ChooseIdeoPreset")
                    {
                        var field = p.GetType().GetField("presetSelection", Inst)!;
                        field.SetValue(p, Enum.Parse(field.FieldType, a.Str("ideo") == "preset" ? "Preset" : "Classic"));
                        break;
                    }
                    throw new CommandError("nothing to set on " + p.GetType().Name + " with these args");
            }
        }

        [Command("page-next", Access.Act, "press Next on the current page; waits for world generation and the landing")]
        internal static object PageNext(Args a)
        {
            var p = Top ?? throw new CommandError("no setup page open");
            if (a.Raw.ContainsKey("saveMode")) throw new CommandError("choose saveMode with page-set before page-next");
            if (p is Page_SelectStoryteller && MessageBox != null) throw new CommandError("answer the open prompt before page-next");
            if (!Press(p)) throw new CommandError("Next is not allowed yet on " + p.GetType().Name + " (fill it with page-set)");
            return new Pending(() =>
            {
                if (LongEventHandler.AnyEventNowOrWaiting) return null;
                if (G.Playing) return new { started = true, map = Find.CurrentMap.uniqueID };
                var w = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
                if (w != null) return new { confirm = w.text.ToString(), hint = "window button=A to accept, B to go back" };
                return Top is Page next && next != p ? Describe(next) : null;
            }, a.EffectiveTimeout, () => new { waiting = true });
        }

        private static Dialog_MessageBox? MessageBox => Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();

        private static bool IsWorkWarning(Dialog_MessageBox box)
        {
            var disabled = StartingPawnUtility.RequiredWorkTypesDisabledForEveryone()
                .Select(w => "  - " + w.gerundLabel.CapitalizeFirst()).ToList();
            return disabled.Count != 0 && box.GetType() == typeof(Dialog_MessageBox) && !box.buttonADestructive &&
                box.text.ToString() == "ConfirmRequiredWorkTypeDisabledForEveryone".Translate(string.Join(Environment.NewLine, disabled)).ToString();
        }

        private static void DismissIntro()
        {
            var intro = Find.WindowStack.Windows.OfType<Dialog_NodeTree>().LastOrDefault();
            var owner = intro?.closeAction?.Method.DeclaringType;
            if (intro != null && (owner == typeof(ScenPart_GameStartDialog) || owner?.DeclaringType == typeof(ScenPart_GameStartDialog))
                && Ui.NodeOf(intro)?.options is { Count: 1 } options && options[0].resolveTree && !options[0].disabled)
                intro.Close(false);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        }

        [Command("newgame", Access.Act, "start a colony {scenario?, storyteller?, difficulty, saveMode: reload|commitment, seed?, coverage?, ideo=classic, dismissIntro=false, timeout=600}. Omit choices already set on the page")]
        private static object Start(Args a)
        {
            if (Current.ProgramState != ProgramState.Entry) throw new CommandError("only from the main menu (main-menu first)");
            if (MessageBox != null) throw new CommandError("answer the open prompt before starting a new game");
            var choices = StorytellerSetup.Parse(a.Raw);
            bool pendingChoices = choices != default;
            if (pendingChoices && Top is not (null or Page_SelectScenario or Page_SelectStoryteller))
                throw new CommandError("already past the storyteller selection page");
            Dialog_MessageBox? workWarning = null;
            if (!(Top is Page)) Find.WindowStack.Add(new Page_SelectScenario());
            var log = new List<string>();
            Page? pressed = null;
            int stall = 0;
            return new Pending(() =>
            {
                if (LongEventHandler.AnyEventNowOrWaiting) return null;
                if (G.Playing)
                {
                    if (a.Bool("dismissIntro", false)) DismissIntro();
                    return new { started = true, map = Find.CurrentMap.uniqueID, steps = log };
                }
                if (MessageBox is Dialog_MessageBox box)
                {
                    if (box != workWarning || Top != pressed || !IsWorkWarning(box))
                        return new { started = false, blocked = box.GetType().Name, steps = log };
                    workWarning = null;
                    log.Add("confirmed: " + box.text.ToString().Split('\n')[0]);
                    box.buttonAAction?.Invoke();
                    box.Close(false);
                    return null;
                }
                var p = Top;
                if (p == null) return ++stall > 600 ? new { started = false, steps = log } : null;
                if (p == pressed) return ++stall > 600 ? new { started = false, stuck = p.GetType().Name, steps = log } : null;
                stall = 0;
                try
                {
                    var args = a;
                    if (p is Page_SelectStartingSite) args = a.With("site", "random");
                    if (p.GetType().Name == "Page_ChooseIdeoPreset") args = a.With("ideo", a.Str("ideo") ?? "classic");
                    log.Add(p.GetType().Name);
                    if (p is Page_SelectStoryteller)
                    {
                        SetStoryteller(p, choices);
                        var current = ReadStoryteller(p);
                        if (!current.CanNext)
                            return new { started = false, stuck = p.GetType().Name, missing = current.Missing(), steps = log };
                        pendingChoices = false;
                    }
                    else if (pendingChoices && p is Page_CreateWorldParams)
                        return new CommandError("storyteller page skipped before choices could be applied");
                    else if ((p is Page_SelectScenario && a.Has("scenario")) || p is Page_CreateWorldParams or Page_SelectStartingSite
                             || p.GetType().Name == "Page_ChooseIdeoPreset")
                        SetOtherPage(p, args);
                    pressed = p;
                    if (MessageBox != null) return new { started = false, blocked = MessageBox.GetType().Name, steps = log };
                    if (!Press(p)) return new { started = false, stuck = p.GetType().Name, steps = log };
                    if (p is Page_ConfigureStartingPawns) workWarning = MessageBox;
                }
                catch (Exception e) { return new CommandError("newgame failed on " + p.GetType().Name + ": " + (e.InnerException ?? e).Message); }
                return null;
            }, a.EffectiveTimeout, () => new { started = false, timeout = true, steps = log });
        }
    }
}
