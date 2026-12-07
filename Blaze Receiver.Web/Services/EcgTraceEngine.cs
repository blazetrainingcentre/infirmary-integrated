/* EcgTraceEngine.cs
 * Blaze Receiver (Web)
 *
 * Renders live scrolling ECG strips from a Mirror-received Physiology, reusing II
 * Library's Strip/CardiacRhythm/Draw classes (identical math to the desktop app's
 * device windows -- none of it is Avalonia-specific). Runs one Strip per standard
 * 12-lead (plus the primary monitor trace is just Lead II of the same set), all fed
 * by the same beat scheduler so every lead stays in sync.
 */

using System;
using System.Collections.Generic;
using II;
using II.Drawing;
using II.Rhythm;
using Timer = II.Timer;

namespace BlazeReceiver.Services {

    public class EcgTraceEngine : IDisposable {
        public static readonly Lead.Values [] TwelveLeads = {
            Lead.Values.ECGI, Lead.Values.ECGII, Lead.Values.ECGIII,
            Lead.Values.ECGAVR, Lead.Values.ECGAVL, Lead.Values.ECGAVF,
            Lead.Values.ECGV1, Lead.Values.ECGV2, Lead.Values.ECGV3,
            Lead.Values.ECGV4, Lead.Values.ECGV5, Lead.Values.ECGV6,
        };

        public static readonly Lead.Values [] MonitorLeads = {
            Lead.Values.ECGII, Lead.Values.SPO2, Lead.Values.ETCO2, Lead.Values.ABP,
        };

        // Length (seconds) of the dedicated bottom-of-screen Lead II rhythm strip on the
        // 12-lead panel -- longer than the 6s snapshot leads, same convention as a real
        // 12-lead printout's continuous rhythm strip, to catch arrhythmias the short
        // snapshot leads could miss between beats.
        public const double RhythmStripLength = 10.0;

        // Primary monitor trace (Lead II) -- kept as its own property for the existing
        // single-strip monitor/defib panels, same instance as Strips[Lead.Values.ECGII].
        public Strip Strip => Strips [Lead.Values.ECGII];

        public IReadOnlyDictionary<Lead.Values, Strip> Strips { get; }

        // Separate Strip instance (not in the Strips dictionary, which only allows one
        // Strip per Lead.Values) so it can run at RhythmStripLength independently of the
        // regular 6s Lead II strip used by the monitor/defib/12-lead-grid panels.
        private readonly Strip _rhythmStripII;
        private bool _rhythmStripActive;

        // Only these leads are scrolled/advanced each tick -- WASM is interpreted (no JIT),
        // so running all 12+ leads' waveform math continuously regardless of which panel is
        // on screen was the actual source of the reported lag, not the JS draw calls. The
        // receiver updates this via SetActiveLeads() whenever it switches panels.
        private HashSet<Lead.Values> _activeLeads = new (MonitorLeads);

        // Set by the receiver's Defib panel while in Sync mode -- mirrors the desktop app's
        // DeviceDefib, which calls Strip.Add_Beat__Defib_Sync() alongside the QRS/ventricular
        // electrical beat so a sync marker is drawn above each sensed beat.
        public bool SyncMode { get; set; }

        // Raised on every R-wave/QRS beat -- the receiver's audio beep hooks this,
        // mirroring the desktop app's PlayAudioTone(ToneSources.ECG/SPO2, ...).
        public event EventHandler? Beat;

        private readonly Physiology _physiology;
        private readonly System.Threading.Timer _beatScheduler;
        private DateTime _nextBreathAt = DateTime.MinValue;

        public EcgTraceEngine (Physiology physiology, Timer timerSimulation) {
            _physiology = physiology;

            Dictionary<Lead.Values, Strip> strips = new ();
            foreach (Lead.Values lead in TwelveLeads)
                strips [lead] = new Strip (lead, timerSimulation);
            foreach (Lead.Values lead in MonitorLeads)
                if (!strips.ContainsKey (lead))
                    strips [lead] = lead == Lead.Values.ETCO2
                        ? new Strip (lead, Strip.DefaultLength * Strip.DefaultRespiratoryCoefficient, timerSimulation)
                        : new Strip (lead, timerSimulation);
            Strips = strips;

            _rhythmStripII = new Strip (Lead.Values.ECGII, RhythmStripLength, timerSimulation);

            // Scrolls every active Strip and checks respiratory breath timing every 20ms --
            // cardiac beats are no longer scheduled here (see OnPhysiologyEvent below).
            _beatScheduler = new System.Threading.Timer (_ => Tick (), null, 0, 20);

            // Draws the defibrillation/pacemaker artifacts the Defib panel's Shock/Pace
            // actions raise on this same Physiology instance -- same event the desktop
            // app's DeviceDefib.OnPhysiologyEvent draws from.
            _physiology.PhysiologyEvent += OnPhysiologyEvent;
        }

        // Mirrors the desktop app's DeviceMonitor.OnPhysiologyEvent exactly: each case just
        // forwards the one beat-fragment Physiology's own cascading cardiac timers just
        // raised to every active Strip. Relying on these real events (instead of a single
        // fixed-interval loop) is what makes AV blocks render correctly -- Physiology's
        // timers already encode the PR-interval delay, Wenckebach's progressive lengthening,
        // Mobitz/3rd-degree dropped and dissociated beats, etc.; the Strip simply needs the
        // atrial and ventricular complexes drawn at the moments they actually occur, with the
        // strip continuing to scroll (via Tick() below) in between.
        private void OnPhysiologyEvent (object? sender, Physiology.PhysiologyEventArgs e) {
            switch (e.EventType) {
                case Physiology.PhysiologyEventTypes.Defibrillation:
                    foreach (Lead.Values lead in _activeLeads)
                        Strips [lead].Add_Beat__Cardiac_Defibrillation (_physiology);
                    if (_rhythmStripActive)
                        _rhythmStripII.Add_Beat__Cardiac_Defibrillation (_physiology);
                    break;

                case Physiology.PhysiologyEventTypes.PacermakerSpike:
                    foreach (Lead.Values lead in _activeLeads)
                        Strips [lead].Add_Beat__Cardiac_Pacemaker (_physiology);
                    if (_rhythmStripActive)
                        _rhythmStripII.Add_Beat__Cardiac_Pacemaker (_physiology);
                    break;

                case Physiology.PhysiologyEventTypes.CardiacBaseline:
                    foreach (Lead.Values lead in _activeLeads)
                        Strips [lead].Add_Beat__Cardiac_Baseline (_physiology);
                    if (_rhythmStripActive)
                        _rhythmStripII.Add_Beat__Cardiac_Baseline (_physiology);
                    break;

                case Physiology.PhysiologyEventTypes.CardiacAtrialElectric:
                    foreach (Lead.Values lead in _activeLeads)
                        Strips [lead].Add_Beat__Cardiac_Atrial_Electrical (_physiology);
                    if (_rhythmStripActive)
                        _rhythmStripII.Add_Beat__Cardiac_Atrial_Electrical (_physiology);
                    break;

                case Physiology.PhysiologyEventTypes.CardiacVentricularElectric:
                    foreach (Lead.Values lead in _activeLeads) {
                        Strip s = Strips [lead];
                        s.Add_Beat__Cardiac_Ventricular_Electrical (_physiology);
                        if (SyncMode)
                            s.Add_Beat__Defib_Sync (_physiology);
                    }
                    if (_rhythmStripActive)
                        _rhythmStripII.Add_Beat__Cardiac_Ventricular_Electrical (_physiology);

                    // The web monitor uses the source app's SpO2 tone. Match its mechanical
                    // trigger: pulseless rhythms (including asystole and PEA) stay silent --
                    // this event simply never fires for them, so no extra gating is needed.
                    Beat?.Invoke (this, EventArgs.Empty);
                    break;

                case Physiology.PhysiologyEventTypes.CardiacAtrialMechanical:
                    foreach (Lead.Values lead in _activeLeads)
                        Strips [lead].Add_Beat__Cardiac_Atrial_Mechanical (_physiology);
                    break;

                case Physiology.PhysiologyEventTypes.CardiacVentricularMechanical:
                    foreach (Lead.Values lead in _activeLeads)
                        Strips [lead].Add_Beat__Cardiac_Ventricular_Mechanical (_physiology);
                    if (_rhythmStripActive)
                        _rhythmStripII.Add_Beat__Cardiac_Ventricular_Mechanical (_physiology);
                    break;
            }
        }

        public void SetActiveLeads (IEnumerable<Lead.Values> leads) => _activeLeads = new HashSet<Lead.Values> (leads);

        public void SetRhythmStripActive (bool active) => _rhythmStripActive = active;

        private void Tick () {
            foreach (Lead.Values lead in _activeLeads)
                Strips [lead].Scroll ();
            if (_rhythmStripActive)
                _rhythmStripII.Scroll ();

            if (_activeLeads.Contains (Lead.Values.ETCO2) && DateTime.UtcNow >= _nextBreathAt) {
                Strip etco2 = Strips [Lead.Values.ETCO2];
                etco2.Add_Breath__Respiratory_Baseline (_physiology);
                etco2.Add_Breath__Respiratory_Inspiration (_physiology);
                etco2.Add_Breath__Respiratory_Expiration (_physiology);
                _nextBreathAt = DateTime.UtcNow.AddSeconds (System.Math.Max (0.5, _physiology.GetRRInterval));
            }
        }

        // Flattened [x0,y0,x1,y1,...] for cheap JS interop marshaling (avoids per-point objects).
        // Without AOT (RunAOTCompilation in BlazeReceiver.csproj, only applied on `dotnet
        // publish`), Blazor's interpreted JSInterop marshaling cost ~100ms per drawTraceBatch
        // call at full resolution (~1300 points/lead) -- that was the actual source of the
        // reported lag, not the C# math or JS canvas draw (both sub-millisecond). Downsampling
        // via maxPoints masked that but visibly flattened fast waveform detail (e.g. atrial
        // flutter's F-waves). With AOT it isn't needed -- full resolution measured ~30fps.
        public double [] GetPointsFlat (Lead.Values lead, int maxPoints = int.MaxValue) => GetPointsFlat (Strips [lead], maxPoints);

        public double [] GetRhythmStripPoints (int maxPoints = int.MaxValue) => GetPointsFlat (_rhythmStripII, maxPoints);

        private static double [] GetPointsFlat (Strip strip, int maxPoints) {
            List<PointD>? points = strip.Points;
            if (points is null)
                return Array.Empty<double> ();

            lock (strip.LockPoints) {
                int stride = System.Math.Max (1, (points.Count + maxPoints - 1) / maxPoints);
                int outCount = (points.Count + stride - 1) / stride;
                double [] flat = new double [outCount * 2];
                int o = 0;
                for (int i = 0; i < points.Count; i += stride) {
                    flat [o * 2] = points [i].X;
                    flat [o * 2 + 1] = points [i].Y;
                    o++;
                }
                return flat;
            }
        }

        public double [] GetPointsFlat () => GetPointsFlat (Lead.Values.ECGII);

        // Times (seconds along the strip, same coordinate space as GetPointsFlat's X) of
        // Defib Sync markers -- the receiver's JS canvas draws a small tick above the trace
        // at each of these, mirroring the desktop app's sync-mode indicator.
        public double [] GetSyncMarkers (Lead.Values lead) {
            Strip strip = Strips [lead];
            lock (strip.LockEvents) {
                if (strip.Events is null)
                    return Array.Empty<double> ();

                List<double> times = new ();
                foreach (II.Drawing.Event e in strip.Events)
                    if (e.Type == II.Drawing.Event.Types.Sync)
                        times.Add (e.X);
                return times.ToArray ();
            }
        }

        // Times of pacemaker spike markers -- same Strip.Events list as sync markers, but
        // filtered to Event.Types.Pacer and drawn with a visually distinct marker (a bright
        // narrow spike rather than the sync triangle) so paced beats are distinguishable,
        // matching the desktop app's pacer spike indicator.
        public double [] GetPacerMarkers (Lead.Values lead) {
            Strip strip = Strips [lead];
            lock (strip.LockEvents) {
                if (strip.Events is null)
                    return Array.Empty<double> ();

                List<double> times = new ();
                foreach (II.Drawing.Event e in strip.Events)
                    if (e.Type == II.Drawing.Event.Types.Pacer)
                        times.Add (e.X);
                return times.ToArray ();
            }
        }

        public void Dispose () {
            _physiology.PhysiologyEvent -= OnPhysiologyEvent;
            _beatScheduler.Dispose ();
        }
    }
}
