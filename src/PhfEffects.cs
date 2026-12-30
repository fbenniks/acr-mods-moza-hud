using System;

namespace MozaHud
{
    /// <summary>What one effect channel of one pedal should do right now.</summary>
    public struct PhfOutput
    {
        public bool On;
        public bool Burst;         // one command that the PHF ends by itself after DurationMs, instead of a stream
        public int DurationMs;
        public int Freq;           // Hz; for road texture the suspension position 0–100
        public double Strength;    // 0–1
    }

    /// <summary>
    /// Turns the car's telemetry into vibration, with the settings of <see cref="PhfSettings"/>. No I/O: call Compute for
    /// every telemetry sample. The PHF makes the vibration itself; it only needs to hear when, how fast and how strong.
    /// </summary>
    public sealed class PhfEffects
    {
        // Streamed effects get a duration a little longer than the time between two commands, so they stop by
        // themselves when MozaHud stops sending.
        public const int StreamMs = 250;
        const int ShiftMs = 100, BiteMs = 60;

        // Lockup and wheel slip as SimHub detects them in AC Rally (documented by AZOM, docs/protocol/devices/mbooster.md):
        // the wheel that locks or spins the most counts. Lock: 0 when it turns 40 % slower than the car moves, 1 at 95 %.
        // Spin: 0 at 30 % faster, 1 at 60 %. On from 0.10, off again under 0.05. Pit House's game data has both as plain
        // on/off, so they play at the set intensity.
        const double LockStart = 0.4, LockFull = 0.95, SpinStart = 0.3, SpinFull = 0.6, OnFrom = 0.10, OffUnder = 0.05;
        const double LockMinBrake = 0.2, SpinMinGas = 0.1, SpinMinOverspeedMs = 2, SpinMaxKmh = 144;
        const double LockRampMs = 5.56, LockSmoothS = 0.058;
        const double SuspensionRangeM = 0.125;   // travel seen while driving: about 0 to 0.12 m
        const double MinLoadN = 200;             // a wheel in the air spins freely: it says nothing about grip

        double _radius = 2.05 / (2 * Math.PI);   // rolling radius (m): SimHub's 2.05 m around, refined while the wheels roll freely
        double _suspension = double.NaN;         // slow average of the front suspension travel
        double _clutchPedal = double.NaN;
        double _lock;
        bool _locked, _spinning;
        int _gear = -1;
        long _lastMs = -1;

        public double WheelRadius { get { return _radius; } }

        /// <summary>Forget the previous sample (new stage, pause): the next one can't count as a gear shift or a bump.</summary>
        public void Reset() { _suspension = _clutchPedal = double.NaN; _gear = -1; _lastMs = -1; _lock = 0; _locked = _spinning = false; }

        /// <summary>Fills outputs[pedal 1–3, effect 0–8]; entries that should be silent have On = false.</summary>
        public void Compute(CarPhysics c, PhfSettings s, long ms, PhfOutput[,] outputs)
        {
            Array.Clear(outputs, 0, outputs.Length);
            double dt = _lastMs < 0 ? 0 : Math.Max(0, Math.Min(0.5, (ms - _lastMs) / 1000.0));
            _lastMs = ms;
            LearnRadius(c);

            bool shifted = false;
            if (c.Gear != 1)   // 1 = neutral: gears pass through it on the way to the next
            {
                shifted = _gear >= 0 && c.Gear != _gear;
                _gear = c.Gear;
            }

            double travel = (c.Suspension[0] + c.Suspension[1]) / 2, position = 50;
            if (double.IsNaN(_suspension)) _suspension = travel;
            else
            {
                position = Math.Max(0, Math.Min(100, 50 + (travel - _suspension) / SuspensionRangeM * 100));
                _suspension += (1 - Math.Exp(-dt)) * (travel - _suspension);
            }

            double pedal = 100 * (1 - Clamp01(c.Clutch)), before = double.IsNaN(_clutchPedal) ? pedal : _clutchPedal;
            _clutchPedal = pedal;

            double lockNow, spinNow;
            WheelsAgainstCar(c, out lockNow, out spinNow);
            _lock += (dt > 0 ? 1 - Math.Exp(-dt / LockSmoothS) : 1) * (lockNow - _lock);
            _locked = c.Brake > LockMinBrake && _lock >= (_locked ? OffUnder : OnFrom);
            _spinning = c.Gas > SpinMinGas && c.SpeedKmh > 1 && c.SpeedKmh < SpinMaxKmh && spinNow >= (_spinning ? OffUnder : OnFrom);

            foreach (var e in PhfSettings.Effects)
                foreach (var p in e.Pedals)
                {
                    if (!s.IsOn(p, e)) continue;
                    double amp = s.Get(p, e, "amp") / 100, level = 0;
                    var o = new PhfOutput { DurationMs = StreamMs, Freq = (int)Math.Round(s.Get(p, e, "freq")) };
                    switch (e.Effect)
                    {
                        case PhfEffect.Engine:
                            o.Freq = EngineFreq(c.Rpm, s.Get(p, e, "rpm_min"), s.Get(p, e, "rpm_max"), o.Freq);
                            if (o.Freq > 0) level = EngineLevel(c.Gas);
                            break;
                        case PhfEffect.TractionControl: level = c.Tc > 0.01 ? 1 : 0; break;
                        case PhfEffect.Abs: level = c.Abs > 0.01 ? 1 : 0; break;
                        case PhfEffect.BrakeThreshold: level = c.Brake * 100 >= s.Get(p, e, "trigger_input") ? 1 : 0; break;
                        case PhfEffect.Lockup: level = _locked ? 1 : 0; break;
                        case PhfEffect.WheelSlip: level = _spinning ? 1 : 0; break;
                        case PhfEffect.GearShift:
                            if (shifted) { level = 1; o.Burst = true; o.DurationMs = ShiftMs; }
                            break;
                        case PhfEffect.ClutchBite:
                            double at = s.Get(p, e, "trigger_input");
                            level = Steps(BiteLevel(pedal - at, s.Get(p, e, "smoothness")));
                            // a quick pedal can jump over the bite point between two samples
                            if (level == 0 && (before - at) * (pedal - at) < 0) { level = 1; o.Burst = true; o.DurationMs = BiteMs; }
                            break;
                        case PhfEffect.RoadTexture:
                            o.Freq = (int)Math.Round(position); o.DurationMs = 0;
                            amp = s.Get(p, e, "intensity") / 100;
                            level = c.SpeedKmh > 3 ? 1 : 0;
                            break;
                    }
                    o.Strength = amp * level;
                    o.On = o.Strength > 0;
                    if (o.On) outputs[(int)p, (int)e.Effect] = o;
                }
        }

        /// <summary>10 Hz at the lowest RPM of the range up to <paramref name="top"/> at the highest and above; 0 below the range.</summary>
        public static int EngineFreq(double rpm, double min, double max, int top)
        {
            if (rpm < min || rpm <= 0) return 0;
            return (int)Math.Round(10 + (top - 10) * Ramp(rpm, min, max));
        }

        /// <summary>Half the set intensity off the throttle, all of it at full throttle.</summary>
        public static double EngineLevel(double gas) { return Steps(0.5 + 0.5 * Clamp01(gas)); }

        /// <summary>1 at the bite point, 0 away from it; smoothness (0–100) widens the zone and fades its edges.</summary>
        public static double BiteLevel(double offPct, double smoothness)
        {
            double inside = 1 - Math.Abs(offPct) / (4 + 0.12 * smoothness);
            if (inside <= 0) return 0;
            return smoothness < 1 ? 1 : Math.Min(1, inside / (smoothness / 100));
        }

        /// <summary>How much the worst wheel locks and spins, 0-1. Wheels in the air don't count.</summary>
        void WheelsAgainstCar(CarPhysics c, out double locks, out double spins)
        {
            locks = spins = 0;
            double v = Math.Abs(c.SpeedKmh) / 3.6;
            for (int i = 0; i < 4; i++)
            {
                if (c.WheelLoad[i] < MinLoadN) continue;
                double w = Math.Abs(c.WheelSpin[i]) * _radius;
                if (v > 1) locks = Math.Max(locks, Ramp(1 - w / v, LockStart, LockFull) * Clamp01(v / LockRampMs));
                if (w - v > SpinMinOverspeedMs) spins = Math.Max(spins, Ramp(w / Math.Max(v, 0.1) - 1, SpinStart, SpinFull));
            }
        }

        // Cars have different tyres. While all four wheels turn equally fast without pedal or slip, they simply roll.
        void LearnRadius(CarPhysics c)
        {
            if (c.SpeedKmh < 40 || c.Brake > 0.02 || c.Gas > 0.6) return;
            double min = double.MaxValue, max = 0, sum = 0;
            for (int i = 0; i < 4; i++)
            {
                if (c.WheelSlip[i] > 0.05 || c.WheelLoad[i] < MinLoadN) return;
                double w = Math.Abs(c.WheelSpin[i]);
                min = Math.Min(min, w); max = Math.Max(max, w); sum += w;
            }
            if (min <= 0 || max > min * 1.02) return;
            double r = c.SpeedKmh / 3.6 / (sum / 4);
            if (r > 0.25 && r < 0.42) _radius += 0.05 * (r - _radius);
        }

        static double Clamp01(double v) { return v > 0 ? (v < 1 ? v : 1) : 0; }
        static double Ramp(double v, double from, double to) { return to <= from ? (v >= from ? 1 : 0) : Clamp01((v - from) / (to - from)); }
        // twentieths: small changes aren't felt and would only send more commands
        static double Steps(double v) { return Math.Round(v * 20) / 20; }
    }
}
