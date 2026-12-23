'use strict';

const referenceWidth = 1280;
const referenceHeight = 750;
const referenceClientTop = 30;
const referenceClientHeight = 720;
const legacyFrame = '0,0,2560,1500';

function gamePreviewLayout(frame, view) {
  if (frame.width !== referenceWidth || !Array.isArray(frame.capture) || frame.occluded) return null;
  if (frame.capture.join(',') === legacyFrame &&
      ((frame.mode === 'window' && frame.height === 750) ||
       (frame.mode === 'screen' && frame.height === 800 && frame.screen?.join(',') === '0,0,2560,1600')))
    return { legacy: true };

  if (frame.mode !== 'window' || view.status !== 'accepted' || !view.foreground || view.stamp !== frame.stamp ||
      !Array.isArray(view.client) || frame.capture.join(',') !== view.capture?.join(','))
    return null;
  const [left, top, right, bottom] = frame.capture;
  const [clientLeft, clientTop, clientRight, clientBottom] = view.client;
  const width = clientRight - clientLeft;
  const height = clientBottom - clientTop;
  if (width < 1280 || width * 9 !== height * 16 ||
      clientLeft < left || clientTop < top || clientRight > right || clientBottom > bottom)
    return null;

  const x = frame.width / (right - left);
  const y = frame.height / (bottom - top);
  const clientX = (clientLeft - left) * x;
  const clientY = (clientTop - top) * y;
  const scaleX = width * x / referenceWidth;
  const scaleY = height * y / referenceClientHeight;
  const toPreview = (refX, refY) => [clientX + refX * scaleX, clientY + (refY - referenceClientTop) * scaleY];
  return {
    legacy: false,
    normalizedWidth: referenceWidth,
    normalizedHeight: referenceHeight,
    source: [clientX, clientY - referenceClientTop * scaleY,
      referenceWidth * scaleX, referenceHeight * scaleY],
    toPreview,
  };
}

function previewRegion(layout, region) {
  if (!layout?.toPreview) return region;
  const [x, y, width, height] = region;
  const [left, top] = layout.toPreview(x, y).map(Math.floor);
  const [right, bottom] = layout.toPreview(x + width, y + height).map(Math.ceil);
  return [left, top, right - left, bottom - top];
}

function normalizationFor(layout, output) {
  return layout.legacy ? undefined : { source: layout.source,
    width: layout.normalizedWidth, height: layout.normalizedHeight, output };
}

module.exports = { gamePreviewLayout, previewRegion, normalizationFor };
