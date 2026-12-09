using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2.Components.Characters;
using GamesByMalcs.Melvor2.Components.Loadouts;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.GameMenus;
using Godot;
using MelvorModLoader;

namespace StyleSwap;

// Swaps to the combat loadout whose attack style beats the current enemy's style.
// Each loadout's style comes from the attack stance the game saved with it.
public class StyleSwapMod : IMod
{
    const int nodeCheckInterval = 30;
    const string toggleName = "StyleSwapToggle";
    const BindingFlags privateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    static readonly PropertyInfo loadoutStancesProp = typeof(PlayerComponent).GetProperty("LoadoutStances", privateInstance);
    static readonly PropertyInfo buttonContainerProp = typeof(LoadoutSelectMenu).GetProperty("ButtonContainer", privateInstance);

    ModContext ctx;
    bool enabled;
    bool failed;
    int frame;
    CheckBox toggle;
    CombatEntity boundCombat;

    // The enemy and enemy style the last decision was made for. A swap happens once per
    // change, so picking a loadout by hand mid-fight is not overridden.
    object decidedEnemy;
    CombatStyle decidedStyle;

    string settingsFile => Path.Combine(ctx.Directory, "enabled.txt");

    public void OnLoad(ModContext ctx)
    {
        this.ctx = ctx;
        if (loadoutStancesProp == null || buttonContainerProp == null)
        {
            ctx.Log("game internals changed, StyleSwap disabled");
            return;
        }
        try { enabled = File.ReadAllText(settingsFile).Trim() == "1"; } catch { enabled = false; }
        ctx.Frame += Update;
        // The game adds its screen, then computes offline progress before any frame reaches a mod.
        // Binding when the screen is added covers that first run.
        ctx.Tree.NodeAdded += node =>
        {
            if (node is not GameView) return;
            try { Bind(); } catch (Exception e) { ctx.Log("early bind failed: " + e.Message); }
        };
    }

    void Update()
    {
        if (++frame % nodeCheckInterval != 0) return;
        EnsureToggle();
        Bind();
    }

    // Subscribes to the loaded save's combat tick. The game raises it on the thread that is ticking,
    // so the decision also runs during offline progress, where mods get no frames.
    void Bind()
    {
        var game = GameAccess.CurrentGame;
        var combat = game != null && game.IsSaveLoaded
            ? game.Entities.GetAllObjects().OfType<CombatEntity>().FirstOrDefault()
            : null;
        if (combat == boundCombat) return;
        if (boundCombat != null) boundCombat.Action.Ticked -= OnCombatTicked;
        boundCombat = combat;
        decidedEnemy = null;
        decidedStyle = null;
        if (combat != null) combat.Action.Ticked += OnCombatTicked;
    }

    // Runs inside the game's tick. An exception here would abort that tick, and during offline
    // progress the whole run, so a failure switches the mod off instead.
    void OnCombatTicked(object sender, EventArgs e)
    {
        var combat = boundCombat;
        if (!enabled || failed || combat == null) return;
        try { Decide(combat); }
        catch (Exception ex)
        {
            failed = true;
            ctx.Log("game internals changed, StyleSwap disabled: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    void Decide(CombatEntity combat)
    {
        var action = combat.Action;
        var enemy = combat.Enemy.Enemy;
        if (action.State != CombatActionState.Fighting || enemy == null)
        {
            decidedEnemy = null;
            decidedStyle = null;
            return;
        }

        var enemyStyle = combat.Enemy.Stats.CombatStyle.Value;
        if (enemy == decidedEnemy && enemyStyle == decidedStyle) return;
        decidedEnemy = enemy;
        decidedStyle = enemyStyle;

        var loadouts = combat.Loadouts;
        if (action.GetCombatTriangleKind(combat.Player.Stats.CombatStyle.Value, enemyStyle, true) == BonusKind.Positive) return;
        if (loadoutStancesProp.GetValue(combat.Player) is not IDictionary stances) return;

        foreach (var slot in loadouts.LoadoutDisplayOrder)
        {
            if (!slot.IsUnlocked || slot == loadouts.CurrentLoadout) continue;
            if (!stances.Contains(slot.Data) || stances[slot.Data] is not AttackStance stance) continue;
            if (action.GetCombatTriangleKind(stance.CombatStyle, enemyStyle, true) != BonusKind.Positive) continue;
            loadouts.SwapToLoadout(slot.Data);
            return;
        }
    }

    // Adds the on/off checkbox as the last row of the combat screen's loadout list.
    // It stays last so the loadout buttons keep the child indices the game's drag reorder uses.
    void EnsureToggle()
    {
        if (toggle != null && GodotObject.IsInstanceValid(toggle) && toggle.IsInsideTree())
        {
            var list = toggle.GetParent();
            if (toggle.GetIndex() != list.GetChildCount() - 1) list.MoveChild(toggle, -1);
            return;
        }
        var menu = GameAccess.FindNode<LoadoutSelectMenu>();
        if (menu == null || buttonContainerProp.GetValue(menu) is not Control buttons) return;

        toggle = new CheckBox
        {
            Name = toggleName,
            Text = "Auto-swap to beat enemy style",
            ButtonPressed = enabled,
            FocusMode = Control.FocusModeEnum.None,
        };
        toggle.Toggled += on =>
        {
            enabled = on;
            decidedEnemy = null;
            decidedStyle = null;
            try { File.WriteAllText(settingsFile, on ? "1" : "0"); } catch (Exception e) { ctx.Log("save failed: " + e.Message); }
        };
        buttons.AddChild(toggle);
    }
}
