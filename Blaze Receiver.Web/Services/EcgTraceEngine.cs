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

        // Primary monitor trace (Lead II) -- kept as its own property for the existing
        // single-strip monitor/defib panels, same instance as Strips[Lead.Values.ECGII].
        public Strip Strip => Strips [Lead.Values.ECGII];

        public IReadOnlyDictionary<Lead.Values, Strip> Strips { get; }

        // Raised on every R-wave/QRS beat -- the receiver's audio beep hooks this,
        // mirroring the desktop app's PlayAudioTone(ToneSources.ECG/SPO2, ...).
        public event EventHandler? Beat;

        private readonly Physiology _physiology;
        private readonly System.Threading.Timer _beatScheduler;
        private DateTime _nextBeatAt = DateTime.MinValue;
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

            // Checks every 20ms whether it's time for the next beat -- cheap, and keeps pace
            // with physiology changes (HR) applied mid-interval by the next Mirror update.
            _beatScheduler = new System.Threading.Timer (_ => Tick (), null, 0, 20);

            // Draws the defibrillation/pacemaker artifacts the Defib panel's Shock/Pace
            // actions raise on this same Physiology instance -- same event the desktop
            // app's DeviceDefib.OnPhysiologyEvent draws from.
            _physiology.PhysiologyEvent += OnPhysiologyEvent;
        }

        private void OnPhysiologyEvent (object? sender, Physiology.PhysiologyEventArgs e) {
            switch (e.EventType) {
                case Physiology.PhysiologyEventTypes.Defibrillation:
                    foreach (Strip s in Strips.Values)
                        s.Add_Beat__Cardiac_Defibrillation (_physiology);
                    break;
                case Physiology.PhysiologyEventTypes.PacermakerSpike:
                    foreach (Strip s in Strips.Values)
                        s.Add_Beat__Cardiac_Pacemaker (_physiology);
                    break;
            }
        }

        private void Tick () {
            foreach (Strip s in Strips.Values)
                s.Scroll ();

            if (DateTime.UtcNow >= _nextBreathAt) {
                Strip etco2 = Strips [Lead.Values.ETCO2];
                etco2.Add_Breath__Respiratory_Baseline (_physiology);
                etco2.Add_Breath__Respiratory_Inspiration (_physiology);
                etco2.Add_Breath__Respiratory_Expiration (_physiology);
                _nextBreathAt = DateTime.UtcNow.AddSeconds (System.Math.Max (0.5, _physiology.GetRRInterval));
            }

            if (DateTime.UtcNow < _nextBeatAt)
                return;

            foreach (Strip s in Strips.Values) {
                s.Add_Beat__Cardiac_Baseline (_physiology);
                s.Add_Beat__Cardiac_Atrial_Electrical (_physiology);
                s.Add_Beat__Cardiac_Ventricular_Electrical (_physiology);
                s.Add_Beat__Cardiac_Ventricular_Mechanical (_physiology);
            }

            Beat?.Invoke (this, EventArgs.Empty);

            _nextBeatAt = DateTime.UtcNow.AddSeconds (System.Math.Max (0.2, _physiology.GetHRInterval));
        }

        // Flattened [x0,y0,x1,y1,...] for cheap JS interop marshaling (avoids per-point objects)
        public double [] GetPointsFlat (Lead.Values lead) {
            Strip strip = Strips [lead];
            List<PointD>? points = strip.Points;
            if (points is null)
                return Array.Empty<double> ();

            lock (strip.LockPoints) {
                double [] flat = new double [points.Count * 2];
                for (int i = 0; i < points.Count; i++) {
                    flat [i * 2] = points [i].X;
                    flat [i * 2 + 1] = points [i].Y;
                }
                return flat;
            }
        }

        public double [] GetPointsFlat () => GetPointsFlat (Lead.Values.ECGII);

        public void Dispose () {
            _physiology.PhysiologyEvent -= OnPhysiologyEvent;
            _beatScheduler.Dispose ();
        }
    }
}
