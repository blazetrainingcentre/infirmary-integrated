/* BroadcasterWebService.cs
 * Blaze Receiver (Web)
 *
 * Browser-side counterpart to II Broadcaster.Android's BroadcasterSession: loads a
 * scenario (or starts from Physiology's own defaults) and broadcasts it to the Mirror
 * server, reusing II Library's Scenario/Physiology/Mirror classes exactly as the Android
 * app does -- down to the same Mirror.Statuses.HOST + Timer_Broadcast.Tick pattern.
 *
 * The one deviation: posting encrypts the payload with II.Encryption.EncryptAES, which
 * calls System.Security.Cryptography.Aes -- unavailable under browser-wasm here (see
 * MirrorClientService's class comment for the confirmed PlatformNotSupportedException).
 * PostStepOnce below re-implements Server.Post_StepMirror's few lines of URL-building
 * (still via II.Server.FormatForPHP) but encrypts through the browser's Web Crypto API
 * instead, using the same II.Encryption.Key/IV bytes.
 */

using System;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using II;
using II.Server;
using Microsoft.JSInterop;
using Timer = II.Timer;

namespace BlazeReceiver.Services {

    public class BroadcasterWebService : IDisposable {
        private static readonly Regex AccessionPattern = new ("^[a-zA-Z0-9]*$");
        private const int SimulationIntervalMs = 10;
        private const int PumpIntervalMs = 100;
        private const int BroadcastIntervalMs = 5000;

        public Timer Timer_Simulation { get; } = new ();
        public Mirror Mirror { get; }
        public Scenario? Scenario { get; private set; }

        private readonly IJSRuntime _js;
        private readonly HttpClient _http = new ();
        private readonly System.Threading.Timer _pump;

        public bool IsBroadcasting => Mirror.Status == Mirror.Statuses.HOST;

        // Guards against PostStepOnce overlapping with itself -- e.g. the periodic
        // AutoUpdate tick firing while an Apply button's own post is still in flight,
        // which raced two HTTP calls and could surface as a stray/garbled server
        // response (same race Mirror.GetStep guards against with its own ThreadLock).
        private bool _posting;

        public bool AutoUpdate { get; set; } = true;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler? StepChanged;

        public BroadcasterWebService (IJSRuntime js) {
            _js = js;
            Mirror = new Mirror (Timer_Simulation);

            Timer_Simulation.Set (SimulationIntervalMs);
            Timer_Simulation.Start ();

            Mirror.TimerUpdate.Tick += (_, _) => {
                if (AutoUpdate)
                    _ = PostStepOnce ();
            };

            _pump = new System.Threading.Timer (_ => {
                Timer_Simulation.Process ();
                Mirror.TimerUpdate.Process ();
            }, null, 0, PumpIntervalMs);
        }

        public async Task LoadScenario (string contents) {
            Scenario? loaded = new (Timer_Simulation);
            await loaded.Load (contents);

            if (loaded.Steps.Count == 0)
                throw new InvalidOperationException ("No steps found in scenario file.");

            Scenario?.Dispose ();
            Scenario = loaded;
            Scenario.StepChanged += (_, _) => StepChanged?.Invoke (this, EventArgs.Empty);
            StepChanged?.Invoke (this, EventArgs.Empty);
        }

        // Starts from Physiology's own built-in defaults (80bpm NSR, 120/80, etc.) when no
        // scenario file is loaded -- lets the broadcaster be used from manual vitals alone.
        public void EnsureScenario () {
            if (Scenario is not null)
                return;

            Scenario = new Scenario (Timer_Simulation, toInit: true);
            Scenario.Current!.Name = "Manual";
            StepChanged?.Invoke (this, EventArgs.Empty);
        }

        private Physiology CurrentPhysiologyOrThrow ()
            => Scenario?.Current?.Physiology ?? throw new InvalidOperationException ("Load a scenario before adjusting parameters.");

        // 12-lead amplitude/elevation arrays (II Simulator exposes one NumericUpDown per lead; this
        // broadcaster exposes one value applied uniformly across all 12 leads instead, same
        // simplification as II Broadcaster.Android's BroadcasterSession).
        private static double [] UniformLeads (double v) => new [] { v, v, v, v, v, v, v, v, v, v, v, v };

        // Full parity with the desktop app's "Apply" (Cardiac) button and II Broadcaster.Android's
        // BroadcasterSession.SetCardiacParameters -- every cardiac/hemodynamic parameter
        // UpdateParameters_Cardiac accepts.
        public async Task SetCardiacParameters (
            int hr, int nsbp, int ndbp, int spo2, double t, CardiacRhythms.Values cardRhythm,
            int cvp, int asbp, int adbp, double co, PulmonaryArteryRhythms.Values paPlacement,
            int psp, int pdp, int icp, int iap, int pacerThreshold, bool pulsParadoxus, bool pulsAlternans, bool elecAlternans,
            Cardiac_Axes.Values cardAxis, double qrsInt, double qtcInt,
            double pAmp, double qAmp, double rAmp, double sAmp, double tAmp, double stElevation) {

            Physiology p = CurrentPhysiologyOrThrow ();

            await p.UpdateParameters_Cardiac (
                hr, nsbp, ndbp, Physiology.CalculateMAP (nsbp, ndbp), spo2, t, cardRhythm,
                cvp, asbp, adbp, Physiology.CalculateMAP (asbp, adbp), co, paPlacement, psp, pdp, Physiology.CalculateMAP (psp, pdp), icp, iap,
                pacerThreshold, pulsParadoxus, pulsAlternans, elecAlternans, cardAxis, qrsInt, qtcInt,
                UniformLeads (pAmp), UniformLeads (qAmp), UniformLeads (rAmp), UniformLeads (sAmp), UniformLeads (tAmp), UniformLeads (stElevation));

            if (IsBroadcasting)
                await PostStepOnce ();
        }

        // Full parity with ApplyPhysiologyParameters_Respiratory.
        public async Task SetRespiratoryParameters (
            int rr, Respiratory_Rhythms.Values respRhythm, int etco2, bool mechVent, double ieI, double ieE) {

            Physiology p = CurrentPhysiologyOrThrow ();
            await p.UpdateParameters_Respiratory (rr, respRhythm, etco2, mechVent, ieI, ieE);

            if (IsBroadcasting)
                await PostStepOnce ();
        }

        // Full parity with ApplyPhysiologyParameters_Obstetric.
        public async Task SetObstetricParameters (
            int fhr, int fhrVar, FetalHeart_Rhythms.Values fhrRhythm,
            int ucFreq, int ucDuration, int ucIntensity, int ucResting) {

            Physiology p = CurrentPhysiologyOrThrow ();
            await p.UpdateParameters_Obstetric (fhr, fhrVar, fhrRhythm, ucFreq, ucDuration, ucIntensity, ucResting);

            if (IsBroadcasting)
                await PostStepOnce ();
        }

        public Task NextStep () => Scenario?.NextStep () ?? Task.CompletedTask;
        public Task LastStep () => Scenario?.LastStep () ?? Task.CompletedTask;

        public async Task<Server.ServerResponse> StartBroadcast (string serverAddress, string accession, string passwordAccess, string passwordEdit) {
            EnsureScenario ();

            if (String.IsNullOrWhiteSpace (serverAddress))
                serverAddress = Mirror.DefaultServer;

            if (String.IsNullOrWhiteSpace (accession) || !AccessionPattern.IsMatch (accession))
                throw new ArgumentException ("Accession key must be alphanumeric and non-empty.");

            Mirror.ServerAddress = serverAddress;
            Mirror.Accession = accession;
            Mirror.PasswordAccess = passwordAccess;
            Mirror.PasswordEdit = passwordEdit;
            Mirror.Status = Mirror.Statuses.HOST;

            Server.ServerResponse resp = await PostStepOnce ();

            if (resp == Server.ServerResponse.ErrorCredentials || resp == Server.ServerResponse.ErrorNameResolution)
                Mirror.Status = Mirror.Statuses.INACTIVE;
            else
                await Mirror.TimerUpdate.ResetStart (BroadcastIntervalMs);

            StatusChanged?.Invoke (this, resp.ToString ());
            return resp;
        }

        public void StopBroadcast () {
            Mirror.Status = Mirror.Statuses.INACTIVE;
            Mirror.TimerUpdate.Stop ();
            StatusChanged?.Invoke (this, Mirror.Statuses.INACTIVE.ToString ());
        }

        // Same request shape as II.Server.Post_StepMirror -- see the class comment for why
        // encryption is delegated to the browser instead of II.Encryption.EncryptAES.
        private async Task<Server.ServerResponse> PostStepOnce () {
            if (Scenario?.Current is null)
                return Server.ServerResponse.NA;

            if (_posting)
                return Server.ServerResponse.NA;
            _posting = true;

            try {
                Scenario.Current.Physiology!.Updated = DateTime.UtcNow;
                Scenario.Step toPost = new (Timer_Simulation) { Physiology = Scenario.Current.Physiology };
                string pStr = toPost.Save ();
                string encrypted = await _js.InvokeAsync<string> ("encryptAesCbc", pStr, Encryption.Key, Encryption.IV);

                string requri = Server.FormatForPHP (
                    $"{Mirror.ServerAddress}{(Mirror.ServerAddress.EndsWith ('/') ? String.Empty : '/')}"
                    + $"mirror_post.php?accession={Mirror.Accession}"
                    + $"&key_access={Encryption.HashSHA256 (Mirror.PasswordAccess)}&key_edit={Encryption.HashSHA256 (Mirror.PasswordEdit)}"
                    + $"&patient={encrypted}&updated={Utility.DateTime_ToString (DateTime.UtcNow)}");

                HttpResponseMessage resp = await _http.GetAsync (requri);
                resp.EnsureSuccessStatusCode ();
                string serverCode = (await resp.Content.ReadAsStringAsync ()).Trim ();

                Server.ServerResponse result = serverCode switch {
                    "BAD_PASSWORD" => Server.ServerResponse.ErrorCredentials,
                    "ENTRY_UPDATED" or "ENTRY_ADDED" => Server.ServerResponse.Success,
                    _ => Server.ServerResponse.NA,
                };

                StatusChanged?.Invoke (this, result.ToString ());
                return result;
            } catch {
                StatusChanged?.Invoke (this, Server.ServerResponse.ErrorNameResolution.ToString ());
                return Server.ServerResponse.ErrorNameResolution;
            } finally {
                _posting = false;
            }
        }

        public void Dispose () {
            _pump.Dispose ();
            Mirror.TimerUpdate.Dispose ();
            Timer_Simulation.Dispose ();
            Scenario?.Dispose ();
            _http.Dispose ();
        }
    }
}
