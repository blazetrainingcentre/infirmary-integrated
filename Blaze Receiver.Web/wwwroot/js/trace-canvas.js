// trace-canvas.js
// Blaze Receiver (Web)
//
// Draws one ECG strip's points onto a <canvas>, each frame, from a flattened
// [x0,y0,x1,y1,...] array handed over from C# (BlazeReceiver.Services.EcgTraceEngine).
// The X/Y -> pixel mapping mirrors II.Rhythm.Tracing.CalculateOffsets (Offsets.Center):
//   pixelX = pointX * (width / stripLengthSeconds)
//   pixelY = (height / 2) + pointY * (-(height / 2) * amplitude)

window.drawTrace = function drawTrace(canvasId, pointsFlat, stripLengthSeconds, amplitude, strokeColor) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return;

    const ctx = canvas.getContext("2d");
    const width = canvas.width, height = canvas.height;

    ctx.clearRect(0, 0, width, height);

    if (!pointsFlat || pointsFlat.length < 4) return;

    const multX = width / stripLengthSeconds;
    const offsetY = height / 2;
    const multY = -(height / 2) * amplitude;

    ctx.strokeStyle = strokeColor || "#00ff66";
    ctx.lineWidth = 2;
    ctx.beginPath();

    for (let i = 0; i < pointsFlat.length; i += 2) {
        const px = pointsFlat[i] * multX;
        const py = offsetY + pointsFlat[i + 1] * multY;
        if (i === 0) ctx.moveTo(px, py);
        else ctx.lineTo(px, py);
    }

    ctx.stroke();
}
