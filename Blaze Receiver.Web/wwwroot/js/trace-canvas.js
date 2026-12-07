// trace-canvas.js
// Blaze Receiver (Web)
//
// Draws one ECG strip's points onto a <canvas>, each frame, from a flattened
// [x0,y0,x1,y1,...] array handed over from C# (BlazeReceiver.Services.EcgTraceEngine).
// The X/Y -> pixel mapping mirrors II.Rhythm.Tracing.CalculateOffsets (Offsets.Center):
//   pixelX = pointX * (width / stripLengthSeconds)
//   pixelY = (height / 2) + pointY * (-(height / 2) * amplitude)

const traceCanvasCache = new Map();
let pendingTraceBatch = null;
let traceAnimationFrame = 0;

function getTraceSurface(canvasId) {
    let surface = traceCanvasCache.get(canvasId);
    if (surface && surface.canvas.isConnected)
        return surface;

    const canvas = document.getElementById(canvasId);
    if (!canvas)
        return null;

    surface = {
        canvas,
        ctx: canvas.getContext("2d"),
        cssWidth: canvas.clientWidth,
        cssHeight: canvas.clientHeight,
        dirty: true
    };
    surface.resizeObserver = new ResizeObserver(entries => {
        const entry = entries[entries.length - 1];
        const size = entry.contentRect;
        surface.cssWidth = size.width;
        surface.cssHeight = size.height;
        surface.dirty = true;
    });
    surface.resizeObserver.observe(canvas);
    traceCanvasCache.set(canvasId, surface);
    return surface;
}

function sizeTraceSurface(surface) {
    const { canvas } = surface;
    const pixelRatio = Math.min(window.devicePixelRatio || 1, 2);
    if (!surface.dirty && surface.pixelRatio === pixelRatio)
        return true;
    if (surface.cssWidth <= 0 || surface.cssHeight <= 0)
        return false;

    // Preserve sharp traces on high-density screens. A cap of 2 prevents extreme mobile
    // DPR values from multiplying canvas work without a visible clinical benefit.
    const width = Math.max(1, Math.round(surface.cssWidth * pixelRatio));
    const height = Math.max(1, Math.round(surface.cssHeight * pixelRatio));
    if (canvas.width !== width || canvas.height !== height) {
        canvas.width = width;
        canvas.height = height;
    }

    surface.pixelRatio = pixelRatio;
    surface.dirty = false;
    return true;
}

function paintTrace(trace) {
    const surface = getTraceSurface(trace.canvasId);
    if (!surface || !sizeTraceSurface(surface))
        return;

    const { canvas, ctx, pixelRatio } = surface;
    const width = canvas.width;
    const height = canvas.height;
    const pointsFlat = trace.points;
    ctx.clearRect(0, 0, width, height);

    if (!pointsFlat || pointsFlat.length < 4)
        return;

    const multX = width / trace.stripLengthSeconds;
    const offsetY = height / 2;
    const multY = -(height / 2) * trace.amplitude;
    ctx.strokeStyle = trace.strokeColor || "#00ff66";
    ctx.lineWidth = Math.max(1.5, 1.5 * pixelRatio);
    ctx.lineJoin = "round";
    ctx.lineCap = "round";
    ctx.beginPath();

    for (let i = 0; i < pointsFlat.length; i += 2) {
        const px = pointsFlat[i] * multX;
        const py = offsetY + pointsFlat[i + 1] * multY;
        if (i === 0)
            ctx.moveTo(px, py);
        else
            ctx.lineTo(px, py);
    }

    ctx.stroke();

    // Defib Sync mode marker: a small downward tick above each sensed QRS, same
    // idea as a real defibrillator's sync indicator above the rhythm trace.
    if (trace.events && trace.events.length) {
        ctx.fillStyle = "#ffea00";
        for (const eventX of trace.events) {
            const px = eventX * multX;
            const tipY = 6 * pixelRatio;
            const baseY = tipY + 8 * pixelRatio;
            ctx.beginPath();
            ctx.moveTo(px, baseY);
            ctx.lineTo(px - 5 * pixelRatio, tipY);
            ctx.lineTo(px + 5 * pixelRatio, tipY);
            ctx.closePath();
            ctx.fill();
        }
    }

    // Pacemaker spike marker: a real pacer's electrical spike is near-instantaneous and
    // otherwise invisible at ECG scale, so (like a real monitor) it's drawn as an artificially
    // tall, narrow vertical line spanning the full trace height -- visually distinct from the
    // sync triangle above, in the pacer's own bright cyan.
    if (trace.pacers && trace.pacers.length) {
        ctx.strokeStyle = "#38e0ff";
        ctx.lineWidth = Math.max (1, 1 * pixelRatio);
        for (const eventX of trace.pacers) {
            const px = eventX * multX;
            ctx.beginPath ();
            ctx.moveTo (px, 0);
            ctx.lineTo (px, height);
            ctx.stroke ();
        }
    }
}

function paintLatestTraceBatch() {
    traceAnimationFrame = 0;
    const batch = pendingTraceBatch;
    pendingTraceBatch = null;
    if (!batch)
        return;

    for (const trace of batch)
        paintTrace(trace);

    // If a newer snapshot arrived while this batch was painting, draw only that newest
    // snapshot on the next browser frame. Old frames never form a latency backlog.
    if (pendingTraceBatch && !traceAnimationFrame)
        traceAnimationFrame = requestAnimationFrame(paintLatestTraceBatch);
}

window.drawTraceBatch = function drawTraceBatch(canvasIds, pointSets, stripLengths, amplitudes, strokeColors, eventSets, pacerSets) {
    const count = Math.min(canvasIds.length, pointSets.length, stripLengths.length, amplitudes.length, strokeColors.length);
    const batch = new Array(count);
    for (let i = 0; i < count; i++) {
        batch[i] = {
            canvasId: canvasIds[i],
            points: pointSets[i],
            stripLengthSeconds: stripLengths[i],
            amplitude: amplitudes[i],
            strokeColor: strokeColors[i],
            events: eventSets ? eventSets[i] : null,
            pacers: pacerSets ? pacerSets[i] : null
        };
    }

    pendingTraceBatch = batch;
    if (!traceAnimationFrame)
        traceAnimationFrame = requestAnimationFrame(paintLatestTraceBatch);
};

window.cancelTraceDrawing = function cancelTraceDrawing() {
    pendingTraceBatch = null;
    if (traceAnimationFrame) {
        cancelAnimationFrame(traceAnimationFrame);
        traceAnimationFrame = 0;
    }
    for (const surface of traceCanvasCache.values())
        surface.resizeObserver?.disconnect();
    traceCanvasCache.clear();
};
