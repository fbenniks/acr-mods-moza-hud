using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MozaHud
{
    /// <summary>The pedal ids the PHF uses. (The ports on its box are labelled the other way round: clutch, brake, throttle.)</summary>
    public enum PhfPedal : byte { Throttle = 1, Brake = 2, Clutch = 3 }

    /// <summary>The PHF's nine effect channels per pedal; the numbers are the channel ids in its protocol.</summary>
    public enum PhfEffect : byte
    {
        TractionControl = 0, Abs = 1, Lockup = 2, BrakeThreshold = 3, Engine = 4, ClutchBite = 5, GearShift = 6, WheelSlip = 7, RoadTexture = 8,
    }

    /// <summary>One slider: Pit House's name for it, and its range, step and unit there.</summary>
    public sealed class PhfOption
    {
        public readonly string Field, Label, Unit, HighField;
        public readonly int Min, Max, Step, Default, HighDefault;

        public PhfOption(string field, string label, int min, int max, string unit, int def, int step = 1, string highField = null, int highDef = 0)
        {
            Field = field; Label = label; Min = min; Max = max; Unit = unit; Default = def; Step = step; HighField = highField; HighDefault = highDef;
        }

        /// <summary>A slider with two handles (the engine's RPM range).</summary>
        public bool IsRange { get { return HighField != null; } }

        public double Clamp(double v) { return double.IsNaN(v) ? Default : Math.Max(Min, Math.Min(Max, v)); }
    }

    public sealed class PhfEffectInfo
    {
        public PhfEffect Effect;
        public string Name;          // in Pit House's parameter names: "brake_" + Name + "_amp"
        public string Title, Tip;
        public PhfPedal[] Pedals;
        public PhfOption[] Options;
    }

    /// <summary>
    /// The PHF effects and their settings, with the same options, ranges and pedals as Pit House's PHF page. Values are kept
    /// under Pit House's own parameter names ("brake_lockup_amp"), so its settings file can be read as it is.
    /// Stored in settings.ini as "phf.&lt;name&gt;". An instance isn't changed after it was handed to the driver: edit a Clone().
    /// </summary>
    public sealed class PhfSettings
    {
        static readonly PhfPedal[] All = { PhfPedal.Throttle, PhfPedal.Brake, PhfPedal.Clutch };
        static readonly PhfPedal[] BrakeOnly = { PhfPedal.Brake }, ClutchOnly = { PhfPedal.Clutch };

        static PhfOption Freq(int min, int max, int def) { return new PhfOption("freq", "Frequency", min, max, "Hz", def); }
        static PhfOption Amp(int min = 0) { return new PhfOption("amp", "Intensity", min, 100, "%", 50); }

        /// <summary>In the order of Pit House's page.</summary>
        public static readonly PhfEffectInfo[] Effects =
        {
            new PhfEffectInfo { Effect = PhfEffect.Engine, Name = "motor_vibration", Title = "Engine vibration", Pedals = All,
                Tip = "Follows the engine: from 10 Hz at the lowest RPM up to the set frequency at the highest, stronger with more throttle.",
                Options = new[] { Freq(60, 100, 60), Amp(), new PhfOption("rpm_min", "RPM range", 500, 20000, "rpm", 500, 100, "rpm_max", 20000) } },
            new PhfEffectInfo { Effect = PhfEffect.TractionControl, Name = "tc", Title = "Traction control", Pedals = All,
                Tip = "While the game reports that traction control is working.",
                Options = new[] { Freq(10, 100, 50), Amp() } },
            new PhfEffectInfo { Effect = PhfEffect.ClutchBite, Name = "clutchpoint", Title = "Clutch bite point", Pedals = ClutchOnly,
                Tip = "When the clutch pedal passes the point where the clutch starts to grip.\nSmoothness widens that point and fades the vibration in and out.",
                Options = new[] { new PhfOption("trigger_input", "Trigger threshold", 50, 100, "%", 75), Freq(10, 100, 50),
                                  new PhfOption("smoothness", "Trigger smoothness", 0, 100, "%", 50), Amp() } },
            new PhfEffectInfo { Effect = PhfEffect.Abs, Name = "abs", Title = "ABS", Pedals = BrakeOnly,
                Tip = "While the game reports that ABS is working.",
                Options = new[] { Freq(10, 100, 20), Amp() } },
            new PhfEffectInfo { Effect = PhfEffect.WheelSlip, Name = "wheel_slip", Title = "Wheel slip", Pedals = All,
                Tip = "While the wheels spin faster than the car moves under throttle. The more they spin, the stronger.",
                Options = new[] { Freq(30, 80, 40), Amp() } },
            new PhfEffectInfo { Effect = PhfEffect.GearShift, Name = "gear_shift_vibration", Title = "Gear shift", Pedals = All,
                Tip = "A short kick when a gear engages.",
                Options = new[] { Freq(20, 100, 50), Amp() } },
            new PhfEffectInfo { Effect = PhfEffect.RoadTexture, Name = "road_texture", Title = "Road texture", Pedals = All,
                Tip = "Bumps and gravel, from the movement of the front suspension.",
                Options = new[] { new PhfOption("intensity", "Intensity", 0, 100, "%", 50) } },
            new PhfEffectInfo { Effect = PhfEffect.BrakeThreshold, Name = "brakethreshold", Title = "Brake threshold", Pedals = BrakeOnly,
                Tip = "While you brake harder than the trigger threshold.",
                Options = new[] { new PhfOption("trigger_input", "Trigger threshold", 50, 100, "%", 75), Freq(10, 100, 50), Amp(2) } },
            new PhfEffectInfo { Effect = PhfEffect.Lockup, Name = "lockup", Title = "Wheel lockup", Pedals = BrakeOnly,
                Tip = "When wheels lock up under braking.",
                Options = new[] { Freq(10, 100, 50), Amp() } },
        };

        public static PhfEffectInfo Info(PhfEffect e) { return Effects.First(x => x.Effect == e); }

        readonly Dictionary<string, double> _values = new Dictionary<string, double>();

        static string Key(PhfPedal p, PhfEffectInfo e, string field) { return p.ToString().ToLowerInvariant() + "_" + e.Name + "_" + field; }

        public PhfSettings()
        {
            foreach (var e in Effects)
                foreach (var p in e.Pedals)
                {
                    _values[Key(p, e, "switch")] = 1;   // like Pit House: everything on at first
                    foreach (var o in e.Options)
                    {
                        _values[Key(p, e, o.Field)] = o.Default;
                        if (o.IsRange) _values[Key(p, e, o.HighField)] = o.HighDefault;
                    }
                }
        }

        public PhfSettings Clone()
        {
            var c = new PhfSettings();
            foreach (var kv in _values) c._values[kv.Key] = kv.Value;
            return c;
        }

        public bool SameAs(PhfSettings o) { return _values.All(kv => Math.Abs(kv.Value - o._values[kv.Key]) < 0.001); }

        public double Get(PhfPedal p, PhfEffectInfo e, string field)
        {
            double v;
            return _values.TryGetValue(Key(p, e, field), out v) ? v : 0;
        }

        public void Set(PhfPedal p, PhfEffectInfo e, string field, double value) { _values[Key(p, e, field)] = value; }

        public bool IsOn(PhfPedal p, PhfEffectInfo e) { return Get(p, e, "switch") > 0; }

        /// <summary>Takes over every value found by <paramref name="find"/> (clamped to its slider's range). Returns how many.</summary>
        int TakeFrom(Func<string, double?> find)
        {
            int n = 0;
            foreach (var e in Effects)
                foreach (var p in e.Pedals)
                {
                    var on = find(Key(p, e, "switch"));
                    if (on.HasValue) { Set(p, e, "switch", on.Value > 0 ? 1 : 0); n++; }
                    foreach (var o in e.Options)
                    {
                        var v = find(Key(p, e, o.Field));
                        if (v.HasValue) { Set(p, e, o.Field, o.Clamp(v.Value)); n++; }
                        if (!o.IsRange) continue;
                        v = find(Key(p, e, o.HighField));
                        if (v.HasValue) { Set(p, e, o.HighField, o.Clamp(v.Value)); n++; }
                        if (Get(p, e, o.HighField) < Get(p, e, o.Field)) Set(p, e, o.HighField, Get(p, e, o.Field));
                    }
                }
            return n;
        }

        // ---------------- settings.ini ----------------

        const string Prefix = "phf.";

        /// <summary>MozaHud's saved PHF settings; the first time, Pit House's (or the defaults without Pit House).</summary>
        public static PhfSettings Load()
        {
            var s = new PhfSettings();
            int n = s.TakeFrom(k => { double v; return Settings.TryGet(Prefix + k, out v) ? v : (double?)null; });
            if (n > 0) return s;
            string file;
            var imported = FromPitHouse(out file);
            Log.Write(imported != null ? "PHF settings taken over from Pit House: " + file : "PHF settings: defaults (no Pit House settings found)");
            if (imported == null) return s;
            imported.Save();
            return imported;
        }

        public void Save() { Settings.SetMany(_values.Select(kv => new KeyValuePair<string, double>(Prefix + kv.Key, kv.Value))); }

        // ---------------- Pit House ----------------

        static string PitHouseDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"MOZA Pit House\LocalParameters\Vibration Module"); }
        }

        /// <summary>
        /// The PHF settings Pit House last used (it keeps one file per PHF; the newest one), or null when there are none.
        /// Read only: MozaHud never changes Pit House's files.
        /// </summary>
        public static PhfSettings FromPitHouse(out string file)
        {
            file = null;
            try
            {
                if (!Directory.Exists(PitHouseDir)) return null;
                foreach (var f in new DirectoryInfo(PitHouseDir).GetFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc))
                {
                    var s = new PhfSettings();
                    if (s.TakeFromJson(File.ReadAllText(f.FullName)) == 0) continue;
                    file = f.FullName;
                    return s;
                }
            }
            catch (Exception ex) { Log.Write("Reading Pit House's PHF settings failed: " + ex.Message); }
            return null;
        }

        // "brake_lockup_amp": { "enabled": true, "value": 29 }
        static readonly Regex JsonValue = new Regex("\"(\\w+)\"\\s*:\\s*\\{[^{}]*?\"value\"\\s*:\\s*(true|false|-?[0-9.]+(?:[eE][-+]?[0-9]+)?)");

        public int TakeFromJson(string json)
        {
            var found = new Dictionary<string, double>();
            foreach (Match m in JsonValue.Matches(json))
            {
                string v = m.Groups[2].Value;
                double d;
                if (v == "true") d = 1;
                else if (v == "false") d = 0;
                else if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) continue;
                found[m.Groups[1].Value] = d;
            }
            return TakeFrom(k => { double v; return found.TryGetValue(k, out v) ? v : (double?)null; });
        }
    }
}
