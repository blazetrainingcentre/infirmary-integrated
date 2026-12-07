/* MirrorClientService.cs
 * Blaze Receiver (Web)
 *
 * Wraps the shared II Library Mirror classes in CLIENT mode: polls the Mirror server for
 * a broadcasted accession and merges received updates directly into a local Physiology
 * object, exactly as the desktop app's Control.axaml.cs OnMirrorTick does.
 *
 * One deliberate deviation from Mirror/Server as-is: Server.Get_StepMirror decrypts the
 * payload with II.Encryption.DecryptAES, which calls System.Security.Cryptography.Aes --
 * confirmed live in this browser to throw PlatformNotSupportedException ("Cryptography_
 * AlgorithmNotSupported, Aes"), because this SDK has no wasm-tools workload installed
 * (that's what gives desktop/Android their native AES; browser-wasm has no such shim by
 * default). The browser's own Web Crypto API supports AES-CBC natively, so GetStepOnce
 * below re-implements Get_StepMirror's few lines of URL-building/parsing (still using
 * II.Server.FormatForPHP and II.Utility.DateTime_FromString) but decrypts via JS interop
 * instead -- using the same II.Encryption.Key/IV bytes, so the algorithm and secret stay
 * defined in one place; only the AES primitive itself is delegated to the browser.
 */

using System;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using II;
using II.Server;
using Microsoft.JSInterop;
using Timer = II.Timer;

namespace BlazeReceiver.Services {

    public class MirrorClientService : IDisposable {
        private static readonly Regex AccessionPattern = new ("^[a-zA-Z0-9]*$");

        private const int SimulationIntervalMs = 10;
        private const int PumpIntervalMs = 100;
        private const int PollIntervalMs = 5000;

        public Timer Timer_Simulation { get; } = new ();
        public Mirror Mirror { get; }
        public Scenario.Step Step { get; }
        public Physiology Physiology => Step.Physiology!;

        private readonly IJSRuntime _js;
        private readonly HttpClient _http = new ();
        private readonly System.Threading.Timer _pump;

        public bool IsConnected => Mirror.Status == Mirror.Statuses.CLIENT;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler? PhysiologyUpdated;

        public MirrorClientService (IJSRuntime js) {
            _js = js;
            Mirror = new Mirror (Timer_Simulation);
            Step = new Scenario.Step (Timer_Simulation);

            Timer_Simulation.Set (SimulationIntervalMs);
            Timer_Simulation.Start ();

            // Drives Physiology's own cascading cardiac/respiratory timers (PR interval,
            // AV block/Wenckebach dropped-beat logic, pacemaker spike timing, etc.) --
            // exactly as the desktop app's Control.axaml.cs wires Timer_Simulation.Tick to
            // Physiology.ProcessTimers. Without this, Physiology.Load() (below) still starts
            // those timers fresh on every Mirror update, but they never tick forward, so the
            // CardiacAtrialElectric/CardiacVentricularElectric/PacermakerSpike events those
            // timers raise (which EcgTraceEngine now draws from) would never fire.
            Timer_Simulation.Tick += Physiology.ProcessTimers;

            Mirror.TimerUpdate.Tick += OnPollTick;

            // Pumps both Timers; Timer.Process() is cheap (just a DateTime check)
            _pump = new System.Threading.Timer (_ => {
                Timer_Simulation.Process ();
                Mirror.TimerUpdate.Process ();
            }, null, 0, PumpIntervalMs);
        }

        public async Task<Server.ServerResponse> Connect (string serverAddress, string accession, string passwordAccess) {
            if (String.IsNullOrWhiteSpace (serverAddress))
                serverAddress = Mirror.DefaultServer;

            if (String.IsNullOrWhiteSpace (accession) || !AccessionPattern.IsMatch (accession))
                throw new ArgumentException ("Accession key must be alphanumeric and non-empty.");

            Mirror.ServerAddress = serverAddress;
            Mirror.Accession = accession;
            Mirror.PasswordAccess = passwordAccess;
            Mirror.PatientUpdated = default;
            Mirror.Status = Mirror.Statuses.CLIENT;

            // Validate credentials/connectivity immediately, same as the desktop dialog does
            Server.ServerResponse resp = await PollOnce ();

            if (resp == Server.ServerResponse.ErrorCredentials || resp == Server.ServerResponse.ErrorNameResolution)
                Mirror.Status = Mirror.Statuses.INACTIVE;
            else
                await Mirror.TimerUpdate.ResetStart (PollIntervalMs);

            StatusChanged?.Invoke (this, resp.ToString ());
            return resp;
        }

        public void Disconnect () {
            Mirror.Status = Mirror.Statuses.INACTIVE;
            Mirror.TimerUpdate.Stop ();
            StatusChanged?.Invoke (this, Mirror.Statuses.INACTIVE.ToString ());
        }

        private void OnPollTick (object? sender, EventArgs e)
            => _ = PollOnce ();

        private async Task<Server.ServerResponse> PollOnce () {
            Server.ServerResponse resp = await GetStepOnce ();
            StatusChanged?.Invoke (this, resp.ToString ());

            if (resp == Server.ServerResponse.Success)
                PhysiologyUpdated?.Invoke (this, EventArgs.Empty);

            return resp;
        }

        // Same request/response shape as II.Server.Get_StepMirror -- see the class comment
        // for why decryption is delegated to the browser instead of II.Encryption.DecryptAES.
        private async Task<Server.ServerResponse> GetStepOnce () {
            if (Mirror.Status != Mirror.Statuses.CLIENT)
                return Server.ServerResponse.NA;

            try {
                string requri = Server.FormatForPHP (
                    $"{Mirror.ServerAddress}{(Mirror.ServerAddress.EndsWith ('/') ? String.Empty : '/')}"
                    + $"mirror_get.php?accession={Mirror.Accession}&accesshash={Encryption.HashSHA256 (Mirror.PasswordAccess)}");

                HttpResponseMessage resp = await _http.GetAsync (requri);
                resp.EnsureSuccessStatusCode ();

                string updated, step;
                using (StringReader sr = new (await resp.Content.ReadAsStringAsync ())) {
                    updated = (await sr.ReadLineAsync ())?.Trim () ?? "";
                    step = (await sr.ReadLineAsync ())?.Trim () ?? "";
                }

                if (String.IsNullOrEmpty (updated) || String.IsNullOrEmpty (step))
                    return Server.ServerResponse.ErrorCredentials;

                DateTime serverUpdated = Utility.DateTime_FromString (updated);
                if (DateTime.Compare (serverUpdated, Mirror.PatientUpdated) <= 0)
                    return Server.ServerResponse.Success;

                Mirror.ServerQueried = DateTime.UtcNow;
                Mirror.PatientUpdated = serverUpdated;

                string decrypted = await _js.InvokeAsync<string> (
                    "decryptAesCbc", step.Replace (' ', '+'), Encryption.Key, Encryption.IV);

                await Step.Load (decrypted);
                return Server.ServerResponse.Success;
            } catch {
                return Server.ServerResponse.ErrorNameResolution;
            }
        }

        public void Dispose () {
            Timer_Simulation.Tick -= Physiology.ProcessTimers;
            _pump.Dispose ();
            Mirror.TimerUpdate.Dispose ();
            Timer_Simulation.Dispose ();
            _http.Dispose ();
        }
    }
}
