// monitor.js
// Blaze Receiver (Web) -- Fullscreen API wrapper for the receiver's monitor display.

window.toggleMonitorFullscreen = function toggleMonitorFullscreen(elementId) {
    const el = document.getElementById(elementId);
    if (!el) return;

    if (!document.fullscreenElement) {
        el.requestFullscreen?.();
    } else {
        document.exitFullscreen?.();
    }
};

window.isMonitorFullscreen = function isMonitorFullscreen() {
    return !!document.fullscreenElement;
};

window.isPageVisible = function isPageVisible() {
    return !document.hidden;
};
