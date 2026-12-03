// audio.js
// Blaze Receiver (Web) -- Web Audio API tone synthesis, standing in for the desktop
// app's MediaPlayer-based ECG/alarm tones (II Simulator/Windows/DeviceMonitor.axaml.cs),
// which rely on LibVLCSharp and WAV assets unavailable under browser-wasm. Muted by
// default, same as a real monitor/defib powering on, and to sidestep browser autoplay
// restrictions until the user's own click enables it.

let audioCtx = null;

function getAudioCtx() {
    if (!audioCtx)
        audioCtx = new (window.AudioContext || window.webkitAudioContext)();
    if (audioCtx.state === "suspended")
        audioCtx.resume();
    return audioCtx;
}

function playSynthTone(freq, durationSec, waveType, volume) {
    try {
        const ctx = getAudioCtx();
        const osc = ctx.createOscillator();
        const gain = ctx.createGain();
        osc.type = waveType || "sine";
        osc.frequency.setValueAtTime(freq, ctx.currentTime);
        gain.gain.setValueAtTime(volume ?? 0.07, ctx.currentTime);
        gain.gain.exponentialRampToValueAtTime(0.0001, ctx.currentTime + durationSec);
        osc.connect(gain);
        gain.connect(ctx.destination);
        osc.start();
        osc.stop(ctx.currentTime + durationSec);
    } catch {
        // Ignore browser autoplay restrictions until the user has interacted with the page
    }
}

// ECG "blip" on each R-wave/QRS beat -- pitch nudged by SpO2, same mapping the desktop
// app's PlayAudioTone(ToneSources.SPO2, ...) uses (II.Math.Lerp(110, 330, spo2 / 100)).
window.playEcgBeep = function playEcgBeep(spo2Percent) {
    const freq = 110 + (330 - 110) * (Math.max(0, Math.min(100, spo2Percent)) / 100);
    playSynthTone(freq, 0.09, "sine", 0.06);
};

window.playChargeTone = function playChargeTone() {
    playSynthTone(440, 0.25, "sawtooth", 0.05);
};

window.playShockThump = function playShockThump() {
    playSynthTone(70, 0.35, "square", 0.12);
};
