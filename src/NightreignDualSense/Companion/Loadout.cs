using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Companion;

internal enum WeaponClass { Unknown, Empty, Unarmed, VeryLight, Light, Medium, Heavy, Colossal, Shield, Bow, Crossbow, Staff, Seal }

internal readonly record struct TriggerPlan(TriggerSetting Left, TriggerSetting Right, WeaponClass Weapon, WeaponClass Guard,
    bool EquipmentKnown, bool StaminaKnown, bool StaffCharge = false);

internal readonly record struct SelectedHand(int Slot, int? Id);

internal readonly record struct Loadout(HandStance? Stance, SelectedHand? Main, SelectedHand? Off)
{
    public SelectedHand? AttackHand => Stance == HandStance.TwoHandedOff ? Off : Main;

    public bool Comparable => Stance switch
    {
        HandStance.OneHanded => Main.HasValue && Off.HasValue,
        HandStance.TwoHandedMain => Main.HasValue,
        HandStance.TwoHandedOff => Off.HasValue,
        _ => false
    };

    public static Loadout Read(EquipmentReading equipment, Evidence evidence)
    {
        if (equipment.Evidence != evidence || equipment.Reason is not null)
            return default;
        var stance = equipment.StanceStatus is { State: EquipmentState.Present, Reason: null } state && state.Evidence == evidence
            && equipment.Stance is HandStance.OneHanded or HandStance.TwoHandedMain or HandStance.TwoHandedOff
            ? equipment.Stance : null;
        return new(stance,
            stance is HandStance.OneHanded or HandStance.TwoHandedMain ? Hand(equipment.MainHandStatus, equipment.MainHandId, evidence) : null,
            stance is HandStance.OneHanded or HandStance.TwoHandedOff ? Hand(equipment.OffHandStatus, equipment.OffHandId, evidence) : null);
    }

    private static SelectedHand? Hand(EquipmentField field, int? id, Evidence evidence)
    {
        if (field.Reason is not null || field.Evidence != evidence || field.SelectedSlot is not (int slot and >= 0 and < 3))
            return null;
        return field.State switch
        {
            EquipmentState.Empty when id is null => new(slot, null),
            EquipmentState.Present when id is >= 0 and <= 0x0ffffffe => new(slot, id),
            _ => null
        };
    }

    public TriggerPlan Plan(Evidence evidence, ResourceReading stamina, WeaponClassesReading? classes)
    {
        if (classes?.Failures is { Count: > 0 })
            classes = null;
        var main = Classify(Main, evidence, classes?.MainHand);
        var off = Classify(Off, evidence, classes?.OffHand);
        var weapon = Stance == HandStance.TwoHandedOff ? off : main;
        var guard = Stance == HandStance.OneHanded ? off : weapon;
        bool staminaKnown = CompanionPolicy.ValidStamina(stamina);
        if (!staminaKnown || stamina.Current <= 0)
            return new(default, default, weapon.Kind, guard.Kind, Comparable, staminaKnown);

        var left = Stance == HandStance.OneHanded || guard.Kind == WeaponClass.Shield
            ? guard.Setting : TriggerSetting.Normal;
        if (evidence == Evidence.StaticCandidate && Comparable && guard.Kind is not WeaponClass.Unknown
            && !(Stance == HandStance.OneHanded && guard.Kind is WeaponClass.Shield or WeaponClass.Staff or WeaponClass.Seal)
            && weapon.Kind != WeaponClass.Shield)
        {
            left = weapon.Setting.IsNormal || NoSkill.Contains(AttackHand?.Id) ? TriggerSetting.Normal
                : TriggerSetting.Resistance(4, weapon.Kind is WeaponClass.Heavy or WeaponClass.Colossal ? 3 : 2);
        }
        var right = weapon.Kind == WeaponClass.Shield ? TriggerSetting.Normal : weapon.Setting;
        if (evidence == Evidence.Fixture && Stance == HandStance.OneHanded)
        {
            if (weapon.Kind == WeaponClass.Bow) right = TriggerSetting.Normal;
            if (guard.Kind != WeaponClass.Shield) left = TriggerSetting.Normal;
        }
        return new(left, right, weapon.Kind, guard.Kind, Comparable, true);
    }

    internal readonly record struct Profile(WeaponClass Kind, TriggerSetting Setting = default);

    private static readonly HashSet<int?> NoSkill = [];

    // Reserve per-row tuning for verified exceptions. Never bypass hand or type validation.
    private static readonly IReadOnlyDictionary<int, Profile> SpecialWeaponOverrides = new Dictionary<int, Profile>();

    private static Profile Classify(SelectedHand? hand, Evidence evidence, WeaponClassReading? row) => hand switch
    {
        null => default,
        { Id: null } => new(WeaponClass.Empty),
        { Id: int id } when evidence == Evidence.StaticCandidate
            && row is { Evidence: Evidence.StaticCandidate, State: EquipmentState.Present, Reason: null,
                        WepType: ushort type, MotionCategory: not null, BaseWeaponId: int key }
            && key == WeaponClassReader.BaseWeaponId(id)
            && WeaponClassReader.WeaponCategoryName(type) is string category && row.Category == category
            => Resolve(key, category, SpecialWeaponOverrides),
        { Id: 10001 } when evidence == Evidence.Fixture => new(WeaponClass.Light),
        { Id: 10002 } when evidence == Evidence.Fixture => new(WeaponClass.Heavy, TriggerSetting.Resistance(5, 3)),
        { Id: 10003 } when evidence == Evidence.Fixture => new(WeaponClass.Shield, TriggerSetting.Resistance(4, 2)),
        { Id: 10004 } when evidence == Evidence.Fixture => new(WeaponClass.Bow, TriggerSetting.Bow(3, 6, 2, 2)),
        _ => default
    };

    internal static Profile Resolve(int key, string category, IReadOnlyDictionary<int, Profile> overrides)
    {
        if (overrides.TryGetValue(key, out var special))
            return special;

        return category switch
        {
            "dagger" or "thrustingSword" or "fist" or "claw" or "handToHand" or "backhandBlade"
                => new(WeaponClass.VeryLight, TriggerSetting.Weapon(2, 5, 2)),
            "perfumeBottle"
                => new(WeaponClass.VeryLight, TriggerSetting.Resistance(3, 1)),
            "torch"
                => new(WeaponClass.VeryLight, TriggerSetting.Normal),
            "straightSword" or "curvedSword" or "beastClaw"
                => new(WeaponClass.Light, TriggerSetting.Resistance(4, 1)),
            "katana" or "twinblade" or "spear"
                => new(WeaponClass.Light, TriggerSetting.Resistance(4, 2)),
            "axe" or "hammer" or "flail" or "heavyThrustingSword" or "lightGreatsword" or "thrustingShield"
                => new(WeaponClass.Medium, TriggerSetting.Resistance(3, 2)),
            "whip"
                => new(WeaponClass.Heavy, TriggerSetting.Resistance(2, 1)),
            "greatsword" or "curvedGreatsword" or "halberd" or "reaper" or "greatKatana"
                => new(WeaponClass.Heavy, TriggerSetting.Resistance(5, 3)),
            "greataxe" or "greatHammer" or "greatSpear"
                => new(WeaponClass.Heavy, TriggerSetting.Resistance(4, 3)),
            "colossalSword" or "colossalWeapon"
                => new(WeaponClass.Colossal, TriggerSetting.Vibration(6, 5, 60)),
            "lightBow" => new(WeaponClass.Bow, TriggerSetting.Bow(2, 6, 3, 2)),
            "bow" => new(WeaponClass.Bow, TriggerSetting.Bow(2, 7, 5, 4)),
            "greatbow" => new(WeaponClass.Bow, TriggerSetting.Bow(3, 8, 7, 6)),
            "crossbow" or "ballista" => new(WeaponClass.Crossbow, TriggerSetting.Resistance(6, 1)),
            "glintstoneStaff" => new(WeaponClass.Staff, TriggerSetting.Resistance(2, 2)),
            "sacredSeal" => new(WeaponClass.Seal, TriggerSetting.Resistance(3, 1)),
            "smallShield" => new(WeaponClass.Shield, TriggerSetting.Resistance(4, 2)),
            "mediumShield" => new(WeaponClass.Shield, TriggerSetting.Resistance(4, 3)),
            "greatshield" => new(WeaponClass.Shield, TriggerSetting.Resistance(4, 4)),
            "unarmed" => new(WeaponClass.Unarmed),
            _ => default
        };
    }
}
