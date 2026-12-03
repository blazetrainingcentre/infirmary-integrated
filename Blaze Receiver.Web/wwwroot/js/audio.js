// audio.js
// Blaze Receiver (Web)
//
// II Library/Classes/Audio.cs does not load heartbeat or defibrillator sound files.
// Audio.ToneGenerator creates 44.1 kHz, mono, 16-bit-equivalent sine-wave PCM in
// memory. This module creates the same samples in Web Audio buffers and adds the
// browser-specific lifecycle needed to unlock and reliably resume audio output.

const II_AUDIO_SAMPLE_RATE = 44100;
const II_AUDIO_AMPLITUDE = 10000 / 32768;
const II_AUDIO_FADE_SAMPLES = 1000;

let audioCtx = null;
let masterGain = null;
let audioEnabled = false;
let heartbeatSource = null;
let chargeSource = null;
let heartbeatTimer = null;
let heartbeatConfig = { heartRate: 0, spo2: 100, hasPulse: false };
let alarmSource = null;
let alarmPriority = null;
let alarmLoadPromise = null;
const alarmBuffers = new Map();
let unlockListenersInstalled = false;
const toneBufferCache = new Map();

function ensureAudioGraph() {
    const AudioContextClass = window.AudioContext || window.webkitAudioContext;
    if (!AudioContextClass)
        return false;

    if (!audioCtx || audioCtx.state === "closed") {
        audioCtx = new AudioContextClass({ latencyHint: "interactive" });
        masterGain = audioCtx.createGain();
        masterGain.gain.value = audioEnabled ? 1 : 0;
        masterGain.connect(audioCtx.destination);
        toneBufferCache.clear();
    }

    return true;
}

function removeUnlockListeners() {
    if (!unlockListenersInstalled)
        return;

    document.removeEventListener("pointerdown", unlockFromGesture, true);
    document.removeEventListener("touchend", unlockFromGesture, true);
    document.removeEventListener("keydown", unlockFromGesture, true);
    unlockListenersInstalled = false;
}

async function resumeAudioContext() {
    if (!ensureAudioGraph())
        return false;

    try {
        if (audioCtx.state === "suspended")
            await audioCtx.resume();

        if (audioCtx.state !== "running")
            return false;

        // WebKit needs a source to start during the gesture, not only resume(). The
        // one-sample silent buffer makes the unlock deterministic without an audible click.
        const silentBuffer = audioCtx.createBuffer(1, 1, audioCtx.sampleRate);
        const silentSource = audioCtx.createBufferSource();
        silentSource.buffer = silentBuffer;
        silentSource.connect(audioCtx.destination);
        silentSource.start(0);
        removeUnlockListeners();
        return true;
    } catch (error) {
        console.warn("Unable to resume monitor audio.", error);
        return false;
    }
}

function unlockFromGesture() {
    // This listener runs in the browser's native user-gesture call stack, before the
    // Blazor click handler crosses the asynchronous JS/.NET boundary.
    void resumeAudioContext();
}

function installUnlockListeners() {
    if (unlockListenersInstalled)
        return;

    document.addEventListener("pointerdown", unlockFromGesture, true);
    document.addEventListener("touchend", unlockFromGesture, true);
    document.addEventListener("keydown", unlockFromGesture, true);
    unlockListenersInstalled = true;
}

function createIIToneBuffer(seconds, frequency) {
    const key = `${seconds}:${frequency}`;
    const cached = toneBufferCache.get(key);
    if (cached)
        return cached;

    const sampleCount = Math.max(1, Math.floor(II_AUDIO_SAMPLE_RATE * seconds));
    const buffer = audioCtx.createBuffer(1, sampleCount, II_AUDIO_SAMPLE_RATE);
    const samples = buffer.getChannelData(0);
    for (let i = 0; i < sampleCount; i++) {
        let sample = II_AUDIO_AMPLITUDE * Math.sin((i / II_AUDIO_SAMPLE_RATE) * frequency * 2 * Math.PI);
        if (i > sampleCount - II_AUDIO_FADE_SAMPLES) {
            // Exact equivalent of Audio.ToneGenerator(..., fixpop: true).
            const fade = Math.max(0, (sampleCount - i) / II_AUDIO_FADE_SAMPLES);
            sample *= fade;
        }
        samples[i] = sample;
    }

    toneBufferCache.set(key, buffer);
    return buffer;
}

function stopSource(source) {
    if (!source)
        return;

    try { source.stop(); } catch { /* already stopped */ }
    try { source.disconnect(); } catch { /* already disconnected */ }
}

function stopHeartbeatScheduler() {
    if (heartbeatTimer !== null)
        clearTimeout(heartbeatTimer);
    heartbeatTimer = null;
}

function scheduleHeartbeat(delayMs) {
    stopHeartbeatScheduler();
    if (!audioEnabled || !heartbeatConfig.hasPulse || heartbeatConfig.heartRate <= 0)
        return;

    heartbeatTimer = setTimeout(async () => {
        heartbeatTimer = null;
        if (!audioEnabled || !heartbeatConfig.hasPulse || heartbeatConfig.heartRate <= 0)
            return;

        await window.playEcgBeep(heartbeatConfig.spo2);
        scheduleHeartbeat(Math.max(200, 60000 / heartbeatConfig.heartRate));
    }, Math.max(0, delayMs));
}

async function loadAlarmBuffers() {
    if (alarmLoadPromise)
        return alarmLoadPromise;

    alarmLoadPromise = Promise.all([
        ["low", "audio/Alarm_Low_Priority.wav"],
        ["medium", "audio/Alarm_Medium_Priority.wav"],
        ["high", "audio/Alarm_High_Priority.wav"]
    ].map(async ([priority, relativeUrl]) => {
        const response = await fetch(new URL(relativeUrl, document.baseURI));
        if (!response.ok)
            throw new Error(`Unable to load ${relativeUrl}: HTTP ${response.status}`);
        const buffer = await audioCtx.decodeAudioData(await response.arrayBuffer());
        alarmBuffers.set(priority, buffer);
    })).catch(error => {
        alarmLoadPromise = null;
        console.warn("Unable to load monitor alarm sounds.", error);
        throw error;
    });

    return alarmLoadPromise;
}

function stopVitalAlarm() {
    stopSource(alarmSource);
    alarmSource = null;
}

async function startVitalAlarm(priority) {
    if (!audioEnabled || !priority)
        return false;
    if (alarmSource && alarmPriority === priority)
        return true;

    stopVitalAlarm();
    await loadAlarmBuffers();
    if (!audioEnabled || alarmPriority !== priority)
        return false;

    const buffer = alarmBuffers.get(priority);
    if (!buffer)
        return false;

    const source = audioCtx.createBufferSource();
    source.buffer = buffer;
    source.loop = true;
    source.connect(masterGain);
    source.start(audioCtx.currentTime);
    alarmSource = source;
    source.onended = () => {
        try { source.disconnect(); } catch { /* already disconnected */ }
        if (alarmSource === source)
            alarmSource = null;
    };
    return true;
}

async function canPlayAudio() {
    if (!audioEnabled || !ensureAudioGraph())
        return false;

    if (audioCtx.state !== "running" && !(await resumeAudioContext()))
        return false;

    return true;
}

async function playIITone(seconds, frequency, sourceType) {
    if (!(await canPlayAudio()))
        return false;

    if (sourceType === "heartbeat") {
        stopSource(heartbeatSource);
        heartbeatSource = null;
    } else if (sourceType === "charge") {
        stopSource(chargeSource);
        chargeSource = null;
    }

    const source = audioCtx.createBufferSource();
    source.buffer = createIIToneBuffer(seconds, frequency);
    source.connect(masterGain);
    source.start(audioCtx.currentTime);

    if (sourceType === "heartbeat")
        heartbeatSource = source;
    else if (sourceType === "charge")
        chargeSource = source;

    source.onended = () => {
        try { source.disconnect(); } catch { /* already disconnected */ }
        if (heartbeatSource === source)
            heartbeatSource = null;
        if (chargeSource === source)
            chargeSource = null;
    };
    return true;
}

window.initializeMonitorAudio = async function initializeMonitorAudio() {
    audioEnabled = true;
    if (!(await resumeAudioContext())) {
        audioEnabled = false;
        return false;
    }

    masterGain.gain.setValueAtTime(1, audioCtx.currentTime);
    return true;
};

window.disableMonitorAudio = function disableMonitorAudio() {
    audioEnabled = false;
    stopHeartbeatScheduler();
    stopSource(heartbeatSource);
    stopSource(chargeSource);
    stopVitalAlarm();
    heartbeatSource = null;
    chargeSource = null;
    if (audioCtx && masterGain)
        masterGain.gain.setValueAtTime(0, audioCtx.currentTime);
    return true;
};

// Matches DeviceMonitor.PlayAudioTone(ToneSources.SPO2): 150 ms at
// II.Math.Lerp(110, 330, SPO2 / 100), triggered only on a mechanical pulse.
window.playEcgBeep = async function playEcgBeep(spo2Percent) {
    const saturation = Math.max(0, Math.min(100, Number(spo2Percent) || 0));
    const frequency = 110 + (330 - 110) * (saturation / 100);
    return await playIITone(0.15, frequency, "heartbeat");
};

// The browser audio clock owns the recurring cadence. This avoids relying on a
// background .NET timer to cross the WASM/JS boundary for every single beat.
window.configureHeartbeatAudio = function configureHeartbeatAudio(heartRate, spo2Percent, hasPulse) {
    const previousRate = heartbeatConfig.heartRate;
    const wasPulsed = heartbeatConfig.hasPulse;
    heartbeatConfig = {
        heartRate: Math.max(0, Number(heartRate) || 0),
        spo2: Math.max(0, Math.min(100, Number(spo2Percent) || 0)),
        hasPulse: Boolean(hasPulse)
    };

    if (!audioEnabled || !heartbeatConfig.hasPulse || heartbeatConfig.heartRate <= 0) {
        stopHeartbeatScheduler();
        stopSource(heartbeatSource);
        heartbeatSource = null;
        return true;
    }

    if (heartbeatTimer === null || !wasPulsed || previousRate !== heartbeatConfig.heartRate)
        scheduleHeartbeat(Math.max(200, 60000 / heartbeatConfig.heartRate));
    return true;
};

window.configureVitalAlarm = async function configureVitalAlarm(priority) {
    const normalized = ["low", "medium", "high"].includes(priority) ? priority : null;
    if (normalized === alarmPriority && (normalized === null || alarmSource))
        return true;

    alarmPriority = normalized;
    stopVitalAlarm();
    if (!normalized || !audioEnabled)
        return true;

    return await startVitalAlarm(normalized);
};

// Matches DeviceDefib.PlayAudioCharge exactly: 3 s at 440 Hz during Charging,
// then 30 s at 660 Hz while Charged. State changes stop the prior buffer first.
window.playChargingTone = async function playChargingTone() {
    return await playIITone(3, 440, "charge");
};

window.playChargedTone = async function playChargedTone() {
    return await playIITone(30, 660, "charge");
};

window.stopChargeTone = function stopChargeTone() {
    stopSource(chargeSource);
    chargeSource = null;
    return true;
};

// Web-only feedback; the desktop source does not add a separate shock sound.
window.playShockThump = async function playShockThump() {
    return await playIITone(0.35, 70, "heartbeat");
};

window.getMonitorAudioDiagnostics = function getMonitorAudioDiagnostics() {
    return {
        supported: Boolean(window.AudioContext || window.webkitAudioContext),
        enabled: audioEnabled,
        contextState: audioCtx?.state ?? "not-created",
        sampleRate: audioCtx?.sampleRate ?? 0,
        heartbeatActive: Boolean(heartbeatSource),
        heartbeatScheduled: heartbeatTimer !== null,
        chargeActive: Boolean(chargeSource),
        alarmPriority,
        alarmActive: Boolean(alarmSource)
    };
};

document.addEventListener("visibilitychange", () => {
    if (!document.hidden && audioEnabled && audioCtx?.state === "suspended")
        void audioCtx.resume();
});

installUnlockListeners();
