using System;

namespace MozaHud
{
    /// <summary>What the PHF driver needs from the base's port (MozaLink; a simulated PHF in tests).</summary>
    public interface IPhfPort
    {
        void SendPhf(byte sub, byte pedal, byte channel, bool on, int durationMs, int freq, int strength);
        void Pump(int ms);
    }

    /// <summary>
    /// Runs the PHF (MOZA's pedal haptics) over the base's serial port: finds it, sends the effects while driving and
    /// plays the settings page's tests. Tick, OnReply, Release and LinkLost are called on the polling thread; the rest
    /// is for the UI.
    ///
    /// Commands are only sent to a PHF that answered. Whatever happens to MozaHud, the pedals fall silent: every command
    /// carries a short duration (engine and road texture stop in the PHF itself about a second after the last one).
    /// </summary>
    public sealed class PhfDriver
    {
        const int QueryEveryMs = 5000, LostAfterMs = 16000;
        const int MaxFramesPerTick = 6;                    // leaves the port free for the torque readings
        const int RefreshMs = 100, SlowRefreshMs = 250;
        const int PausedAfterMs = 200;                     // physics stood still this long: paused or loading

        struct Channel
        {
            public bool On;                 // streaming: needs a stop command
            public int Freq; public double Strength;
            public long SentAt, BurstUntil;
        }

        sealed class TestRun { public PhfPedal Pedal; public PhfEffectInfo Effect; public PhfSettings Settings; public long Start = -1; public int Kicks; }

        readonly PhfEffects _effects = new PhfEffects();
        readonly PhfOutput[,] _want = new PhfOutput[4, 9];
        readonly PhfOutput[,] _bursts = new PhfOutput[4, 9];   // waiting to be sent
        readonly Channel[,] _sent = new Channel[4, 9];
        int _next;                                             // round robin over the 27 channels

        volatile PhfSettings _settings;
        volatile bool _on, _connected;
        volatile TestRun _test;
        volatile string _linkProblem = "Starting…";

        long _nextQuery, _lastReply = long.MinValue / 2, _packetAt;
        int _packet = int.MinValue;
        bool _driving;
        long _driveStart; int _frames, _replies, _absSeen, _tcSeen, _samples;

        public PhfDriver()
        {
            double v;
            _on = !Settings.TryGet("phf_on", out v) || v > 0;
            _settings = PhfSettings.Load();
        }

        // ---------------- for the UI ----------------

        /// <summary>The settings in use. Set also saves them.</summary>
        public PhfSettings Current
        {
            get { return _settings; }
            set { _settings = value; value.Save(); }
        }

        /// <summary>Effects while driving on or off (tests always work).</summary>
        public bool On
        {
            get { return _on; }
            set { if (_on == value) return; _on = value; Settings.Set("phf_on", value ? 1 : 0); }
        }

        public bool Connected { get { return _connected; } }

        /// <summary>A PHF answered now or some time before on this PC.</summary>
        public bool EverSeen { get { double v; return _connected || (Settings.TryGet("phf_seen", out v) && v > 0); } }

        /// <summary>Why there's no connection to the base, or null (set by the polling loop).</summary>
        public string LinkProblem { set { _linkProblem = value; } }

        public string Status { get { return _connected ? "PHF connected" : _linkProblem ?? "No PHF found on the wheelbase"; } }

        /// <summary>Plays one effect on one pedal for a few seconds with these settings (they don't have to be saved).</summary>
        public void Test(PhfPedal pedal, PhfEffectInfo effect, PhfSettings settings)
        {
            _test = new TestRun { Pedal = pedal, Effect = effect, Settings = settings };
        }

        /// <summary>Changed sliders are felt at once in a running test.</summary>
        public void UpdateTest(PhfSettings settings) { var t = _test; if (t != null) t.Settings = settings; }

        public void StopTest() { _test = null; }

        public bool IsTesting(PhfPedal pedal, PhfEffectInfo effect) { var t = _test; return t != null && t.Pedal == pedal && t.Effect == effect; }

        // ---------------- polling thread ----------------

        /// <summary>A reply from the PHF: 01, 01 set / 02 query, pedal, channel, on, duration, frequency, strength.</summary>
        public void OnReply(byte[] payload, long ms)
        {
            _lastReply = ms;
            _replies++;
            if (_connected) return;
            _connected = true;
            Log.Write("PHF connected (effects " + (_on ? "on" : "off") + ")");
            Settings.Set("phf_seen", 1);
        }

        /// <summary>Call about every 25–30 ms while the port is open.</summary>
        public void Tick(IPhfPort link, long ms, bool onStage)
        {
            Tick(link, ms, _on && _connected && onStage ? GameTelemetry.ReadCar() : null);
        }

        /// <summary>The same with a given telemetry sample (null: not on a stage).</summary>
        public void Tick(IPhfPort link, long ms, CarPhysics car)
        {
            if (ms >= _nextQuery)
            {
                _nextQuery = ms + QueryEveryMs;
                link.SendPhf(2, (byte)PhfPedal.Brake, 0, false, 0, 0, 0);   // only asks for a channel's state
            }
            if (_connected && ms - _lastReply > LostAfterMs)
            {
                _connected = false;
                Log.Write("PHF doesn't answer any more");
                Forget();
            }
            if (!_connected) { _test = null; return; }

            if (car != null && car.Packet != _packet) { _packet = car.Packet; _packetAt = ms; }
            bool driving = car != null && ms - _packetAt < PausedAfterMs;
            if (driving != _driving) DrivingChanged(driving, ms);
            if (driving)
            {
                _effects.Compute(car, _settings, ms, _want);
                _samples++; if (car.Abs > 0.01) _absSeen++; if (car.Tc > 0.01) _tcSeen++;
            }
            else Array.Clear(_want, 0, _want.Length);

            var t = _test;
            if (t != null) PlayTest(t, ms);
            Send(link, ms);
        }

        void DrivingChanged(bool driving, long ms)
        {
            _driving = driving;
            _effects.Reset();
            if (driving) { _driveStart = ms; _frames = _replies = _absSeen = _tcSeen = _samples = 0; return; }
            // ABS and traction control: which cars report them isn't known yet
            if (ms - _driveStart > 10000)
                Log.Write(string.Format("PHF: {0} s of driving, {1} commands, {2} replies, ABS in {3} and TC in {4} of {5} samples, wheel radius {6:0.000} m",
                    (ms - _driveStart) / 1000, _frames, _replies, _absSeen, _tcSeen, _samples, _effects.WheelRadius));
        }

        // Tests play the effect as it is in the game, on this pedal only.
        void PlayTest(TestRun t, long ms)
        {
            if (t.Start < 0) t.Start = ms;
            double s = (ms - t.Start) / 1000.0;
            var e = t.Effect; var set = t.Settings; var p = t.Pedal;
            var o = new PhfOutput { On = true, DurationMs = PhfEffects.StreamMs, Freq = (int)Math.Round(set.Get(p, e, "freq")), Strength = set.Get(p, e, "amp") / 100 };
            double length = 2;
            switch (e.Effect)
            {
                case PhfEffect.Engine:   // revs up through the RPM range at full throttle
                    length = 3;
                    double lo = set.Get(p, e, "rpm_min"), hi = set.Get(p, e, "rpm_max");
                    o.Freq = PhfEffects.EngineFreq(lo + (hi - lo) * Math.Min(1, s / 2.5), lo, hi, o.Freq);
                    break;
                case PhfEffect.GearShift:   // three shifts
                    length = 1.5;
                    o.On = t.Kicks < 3 && s >= t.Kicks * 0.5; o.Burst = true; o.DurationMs = 100;
                    if (o.On) t.Kicks++;
                    break;
                case PhfEffect.ClutchBite:   // the pedal comes up slowly through the bite point
                    o.Strength *= PhfEffects.BiteLevel(20 - 20 * s, set.Get(p, e, "smoothness"));
                    break;
                case PhfEffect.RoadTexture:   // rough gravel
                    o.Strength = set.Get(p, e, "intensity") / 100; o.DurationMs = 0;
                    o.Freq = (int)Math.Round(50 + 30 * Math.Sin(2 * Math.PI * 3.1 * s) + 18 * Math.Sin(2 * Math.PI * 7.3 * s));
                    break;
            }
            if (s >= length) { if (_test == t) _test = null; o.On = false; }
            if (o.Strength <= 0) o.On = false;
            _want[(int)p, (int)e.Effect] = o;
        }

        void Send(IPhfPort link, long ms)
        {
            int budget = MaxFramesPerTick;
            // stops first: a missed one is a pedal that keeps buzzing; then the kicks, which are only felt on time
            for (int p = 1; p <= 3; p++)
                for (int c = 0; c < 9; c++)
                {
                    var w = _want[p, c];
                    if (w.On && w.Burst) _bursts[p, c] = w;
                    else if (!w.On && _sent[p, c].On && budget > 0) { Stop(link, p, c); budget--; }
                }
            for (int p = 1; p <= 3; p++)
                for (int c = 0; c < 9; c++)
                {
                    if (!_bursts[p, c].On || budget <= 0) continue;
                    var b = _bursts[p, c];
                    _bursts[p, c].On = false;
                    Command(link, p, c, b);
                    _sent[p, c] = new Channel { BurstUntil = ms + b.DurationMs };
                    budget--;
                }
            for (int n = 0; n < 27 && budget > 0; n++)
            {
                int at = (_next + n) % 27, p = at / 9 + 1, c = at % 9;
                var w = _want[p, c];
                if (!w.On || w.Burst) continue;
                var was = _sent[p, c];
                bool slow = c == (int)PhfEffect.Engine || c == (int)PhfEffect.RoadTexture;
                bool due = !was.On || w.Freq != was.Freq || Math.Abs(w.Strength - was.Strength) > 0.002 || ms - was.SentAt >= (slow ? SlowRefreshMs : RefreshMs);
                if (!due) continue;
                Command(link, p, c, w);
                _sent[p, c] = new Channel { On = true, Freq = w.Freq, Strength = w.Strength, SentAt = ms };
                budget--;
                if (budget == 0) _next = at + 1;
            }
        }

        void Command(IPhfPort link, int pedal, int channel, PhfOutput o)
        {
            link.SendPhf(1, (byte)pedal, (byte)channel, true, o.DurationMs, o.Freq, (int)Math.Round(65535 * Math.Min(1, o.Strength)));
            _frames++;
        }

        void Stop(IPhfPort link, int pedal, int channel)
        {
            link.SendPhf(1, (byte)pedal, (byte)channel, false, 0, 0, 0);
            _sent[pedal, channel] = new Channel();
            _frames++;
        }

        /// <summary>Silences the pedals before the port is closed (exit, or released for Pit House).</summary>
        public void Release(IPhfPort link, long ms)
        {
            try
            {
                bool any = false;
                for (int p = 1; p <= 3; p++)
                    for (int c = 0; c < 9; c++)
                        if (_sent[p, c].On || _sent[p, c].BurstUntil > ms) { Stop(link, p, c); any = true; }
                if (any) link.Pump(20);   // let the commands leave before the port closes
            }
            catch (Exception ex) { Log.Write("Stopping the PHF failed (it stops by itself): " + ex.Message); }
            LinkLost();
        }

        /// <summary>The port is gone: start over when it's back.</summary>
        public void LinkLost() { _connected = false; _nextQuery = 0; Forget(); }

        void Forget()
        {
            _test = null; _driving = false; _packet = int.MinValue;
            _effects.Reset();
            Array.Clear(_sent, 0, _sent.Length);
            Array.Clear(_bursts, 0, _bursts.Length);
        }
    }
}
