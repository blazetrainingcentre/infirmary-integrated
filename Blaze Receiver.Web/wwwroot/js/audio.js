// audio.js
// Blaze Receiver (Web) -- Web Audio API tone synthesis, standing in for the desktop
// app's MediaPlayer-based ECG/alarm tones (II Simulator/Windows/DeviceMonitor.axaml.cs),
// which rely on LibVLCSharp and WAV assets unavailable under browser-wasm. Muted by
// default, same as a real monitor/defib powering on, and to sidestep browser autoplay
// restrictions until the user's own click enables it.

let audioCtx = null;
let masterGain = null;

// Must be awaited directly from a user click. Calling resume() without awaiting it and
// then starting an oscillator races the browser's autoplay policy, which was why the
// previous implementation could report "Audio: On" while remaining completely silent.
window.initializeMonitorAudio = async function initializeMonitorAudio() {
    try {
        const AudioContextClass = window.AudioContext || window.webkitAudioContext;
        if (!AudioContextClass) {
            console.warn("Web Audio is not supported by this browser.");
            return false;
        }

        if (!audioCtx || audioCtx.state === "closed")
            audioCtx = new AudioContextClass();

        if (!masterGain) {
            masterGain = audioCtx.createGain();
            masterGain.gain.value = 1;
            masterGain.connect(audioCtx.destination);
        }

        if (audioCtx.state === "suspended")
            await audioCtx.resume();

        return audioCtx.state === "running";
    } catch (error) {
        console.warn("Unable to start monitor audio.", error);
        return false;
    }
};

function playSynthTone(freq, durationSec, waveType, volume) {
    try {
        if (!audioCtx || audioCtx.state !== "running" || !masterGain)
            return false;

        const ctx = audioCtx;
        const osc = ctx.createOscillator();
        const gain = ctx.createGain();
        osc.type = waveType || "sine";
        osc.frequency.setValueAtTime(freq, ctx.currentTime);
        gain.gain.setValueAtTime(volume ?? 0.07, ctx.currentTime);
        gain.gain.exponentialRampToValueAtTime(0.0001, ctx.currentTime + durationSec);
        osc.connect(gain);
        gain.connect(masterGain);
        osc.start(ctx.currentTime);
        osc.stop(ctx.currentTime + durationSec);
        return true;
    } catch (error) {
        console.warn("Unable to play monitor tone.", error);
        return false;
    }
}

// ECG "blip" on each R-wave/QRS beat -- matches the desktop app's DeviceMonitor/DeviceDefib
// PlayAudioTone(ToneSources.SPO2, ...): 150ms sine at II.Math.Lerp(110, 330, spo2 / 100).
window.playEcgBeep = function playEcgBeep(spo2Percent) {
    const freq = 110 + (330 - 110) * (Math.max(0, Math.min(100, spo2Percent)) / 100);
    return playSynthTone(freq, 0.15, "sine", 0.3);
};

// Continuous tone, same idea as the desktop app's charge/ready drone (DeviceDefib.
// PlayAudioCharge loops a 440Hz tone while Charging and a 660Hz tone while Charged,
// instead of a one-shot blip) -- held open via stopChargeTone() rather than a fixed
// duration, since charge time/energy level can vary.
let chargeOsc = null;

function stopChargeOscillator() {
    if (chargeOsc) {
        try { chargeOsc.stop(); } catch { /* already stopped */ }
        chargeOsc.disconnect();
        chargeOsc = null;
    }
}

function startChargeDrone(freq, volume) {
    stopChargeOscillator();
    if (!audioCtx || audioCtx.state !== "running" || !masterGain)
        return false;

    const osc = audioCtx.createOscillator();
    const gain = audioCtx.createGain();
    osc.type = "sine";
    osc.frequency.setValueAtTime(freq, audioCtx.currentTime);
    gain.gain.setValueAtTime(volume, audioCtx.currentTime);
    osc.connect(gain);
    gain.connect(masterGain);
    osc.start();
    chargeOsc = osc;
    return true;
}

window.playChargingTone = function playChargingTone() {
    return startChargeDrone(440, 0.22);
};

window.playChargedTone = function playChargedTone() {
    return startChargeDrone(660, 0.22);
};

window.stopChargeTone = function stopChargeTone() {
    stopChargeOscillator();
    return true;
};

// Not present in the desktop source (Defibrillate()/Cardiovert() trigger no dedicated
// sound there) -- kept as a web-only embellishment for shock feedback.
window.playShockThump = function playShockThump() {
    return playSynthTone(70, 0.35, "square", 0.45);
};
