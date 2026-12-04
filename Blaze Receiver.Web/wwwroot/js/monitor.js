// monitor.js
// Blaze Receiver (Web) -- Fullscreen API wrapper for the receiver's monitor display.

function isMobileOrTabletViewport() {
    return window.matchMedia("(max-width: 1180px)").matches
        || window.matchMedia("(pointer: coarse)").matches;
}

async function lockMonitorLandscape() {
    if (!isMobileOrTabletViewport() || !screen.orientation?.lock)
        return;

    try {
        await screen.orientation.lock("landscape");
    } catch {
        // Orientation locking is not supported by every mobile browser (notably iOS
        // Safari). Fullscreen remains usable and CSS continues to adapt normally.
    }
}

window.toggleMonitorFullscreen = async function toggleMonitorFullscreen(elementId) {
    const el = document.getElementById(elementId);
    if (!el) return;

    if (!document.fullscreenElement) {
        if (!el.requestFullscreen)
            return;

        try {
            await el.requestFullscreen();
            await lockMonitorLandscape();
        } catch {
            // A browser may reject fullscreen when it is unavailable or no longer tied
            // to the initiating user gesture. Leave the current layout unchanged.
        }
    } else {
        try {
            await document.exitFullscreen?.();
        } finally {
            screen.orientation?.unlock?.();
        }
    }
};

window.isMonitorFullscreen = function isMonitorFullscreen() {
    return !!document.fullscreenElement;
};

window.isPageVisible = function isPageVisible() {
    return !document.hidden;
};

document.addEventListener("fullscreenchange", () => {
    if (!document.fullscreenElement)
        screen.orientation?.unlock?.();
});
