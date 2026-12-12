import { TRIANGLE_TIP_INDEX } from './geometry.js';

const SVG_NS = 'http://www.w3.org/2000/svg';
const HALF_WIDTH = 32;
const HALF_HEIGHT = 22;
const METRES_PER_DEGREE = Math.PI * 6371008.8 / 180;

function readJson(value) {
    try {
        return value ? JSON.parse(value) : null;
    } catch (error) {
        if (error instanceof SyntaxError) return null;
        throw error;
    }
}

function featureOf(geoJson) {
    return geoJson?.type === 'Feature' ? geoJson : { geometry: geoJson };
}

function featuresOf(geoJson) {
    return geoJson?.type === 'FeatureCollection' && Array.isArray(geoJson.features)
        ? geoJson.features.filter(Boolean) : [featureOf(geoJson)];
}

function isPosition(position) {
    return Array.isArray(position)
        && Number.isFinite(position[0]) && Math.abs(position[0]) <= 180
        && Number.isFinite(position[1]) && Math.abs(position[1]) <= 90;
}

function localProjection([longitude, latitude]) {
    // At delivery-map scale, local metres preserve direction and a usable paper scale.
    const metresPerDegreeEast = METRES_PER_DEGREE * Math.cos(latitude * Math.PI / 180);
    return ([lng, lat]) => [metresPerDegreeEast * (lng - longitude), METRES_PER_DEGREE * (latitude - lat)];
}

function geometries(geometry) {
    if (!geometry) return [];
    const { type, coordinates } = geometry;
    if (type !== 'GeometryCollection' && !Array.isArray(coordinates)) return [];
    switch (type) {
        case 'GeometryCollection': return Array.isArray(geometry.geometries) ? geometry.geometries.flatMap(geometries) : [];
        case 'MultiPolygon': return coordinates.map(polygon => ({ type: 'Polygon', coordinates: polygon }));
        case 'MultiLineString': return coordinates.map(line => ({ type: 'LineString', coordinates: line }));
        case 'MultiPoint': return coordinates.map(point => ({ type: 'Point', coordinates: point }));
        default: return [geometry];
    }
}

function svgElement(tag, attributes = {}, label) {
    const element = document.createElementNS(SVG_NS, tag);
    for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
    if (label) element.textContent = label;
    return element;
}

function drawLabel(svg, x, y, label, size = 1.65) {
    svg.append(svgElement('text', {
        x, y, 'font-size': size, 'text-anchor': 'middle', 'dominant-baseline': 'central',
        fill: '#24221d', stroke: '#fff', 'stroke-width': 0.6, 'paint-order': 'stroke',
    }, label));
}

function visibleBounds(points) {
    if (points.length === 0) return null;
    let left = Infinity, right = -Infinity, top = Infinity, bottom = -Infinity;
    for (const [x, y] of points) {
        left = Math.min(left, x);
        right = Math.max(right, x);
        top = Math.min(top, y);
        bottom = Math.max(bottom, y);
    }

    if (left > HALF_WIDTH || right < -HALF_WIDTH || top > HALF_HEIGHT || bottom < -HALF_HEIGHT) return null;
    return [left, right, top, bottom];
}

function pathData(rings, closed) {
    return rings.map(ring => {
        const points = ring.map(point => point.map(value => value.toFixed(2)).join(',')).join(' L');
        return 'M' + points + (closed ? ' Z' : '');
    }).join(' ');
}

function drawFeature(svg, feature, project, style, label) {
    for (const geometry of geometries(feature?.geometry)) {
        const { type, coordinates } = geometry;
        if (type === 'Point') {
            if (!isPosition(coordinates)) continue;
            const [x, y] = project(coordinates);
            if (!visibleBounds([[x, y]])) continue;
            svg.append(svgElement('circle', { cx: x, cy: y, r: 0.55, fill: style.stroke }));
            if (label) drawLabel(svg, x, y - 1.6, label);
            continue;
        }

        const closed = type === 'Polygon';
        const rawRings = closed ? coordinates : type === 'LineString' ? [coordinates] : [];
        const rings = rawRings.filter(ring => Array.isArray(ring) && ring.length >= (closed ? 4 : 2) && ring.every(isPosition))
            .map(ring => ring.map(project));
        const bounds = visibleBounds(rings.flat());
        if (!bounds) continue;

        svg.append(svgElement('path', {
            ...style, fill: closed ? style.fill : 'none', d: pathData(rings, closed), 'fill-rule': 'evenodd',
        }));
        if (label) {
            const [left, right, top, bottom] = bounds;
            const x = (Math.max(left, -HALF_WIDTH) + Math.min(right, HALF_WIDTH)) / 2;
            let y = (Math.max(top, -HALF_HEIGHT) + Math.min(bottom, HALF_HEIGHT)) / 2;
            if (Math.abs(x) < 6 && Math.abs(y) < 4) y = 5;
            drawLabel(svg, x, y, label);
        }
    }
}

function drawMap(center, placement, neighbors, camps, limitZone, zones) {
    const project = localProjection(center);
    const svg = svgElement('svg', {
        viewBox: '-32 -22 64 44', width: 64, height: 44, overflow: 'hidden',
        role: 'img', 'aria-label': 'North-up local plan with the container footprint, site features and a 10 metre scale',
    });
    svg.append(svgElement('rect', { x: -32, y: -22, width: 64, height: 44, fill: '#fff' }));
    for (const boundary of limitZone) {
        drawFeature(svg, boundary, project, { fill: 'none', stroke: '#34312a', 'stroke-width': 0.3, 'stroke-dasharray': '1 0.6' });
    }
    for (const camp of camps) {
        drawFeature(svg, camp.feature, project, { fill: 'none', stroke: '#787369', 'stroke-width': 0.24 }, camp.name);
    }
    for (const zone of zones) {
        const label = typeof zone.properties?.name === 'string' ? zone.properties.name : undefined;
        drawFeature(svg, zone, project, { fill: 'none', stroke: '#878177', 'stroke-width': 0.22, 'stroke-dasharray': '0.5 0.35' }, label);
    }
    for (const neighbor of neighbors) {
        if (neighbor !== placement) {
            drawFeature(svg, neighbor, project, { fill: '#dedbd2', stroke: '#656055', 'stroke-width': 0.24 });
        }
    }
    drawFeature(svg, placement, project, { fill: '#fbdf8b', stroke: '#211e17', 'stroke-width': 0.52 });

    const ring = placement.geometry.coordinates[0];
    const tip = ring?.[TRIANGLE_TIP_INDEX];
    if (ring?.length === 8 && isPosition(tip)) {
        const [x, y] = project(tip);
        svg.append(svgElement('circle', { cx: x, cy: y, r: 0.56, fill: '#211e17' }));
    }

    drawLabel(svg, 27, -18, 'N', 1.9);
    svg.append(svgElement('path', { d: 'M25.8,-13.7 L27,-16 L28.2,-13.7 Z', fill: '#211e17' }));
    svg.append(svgElement('path', { d: 'M-28,18 V19 H-18 V18', fill: 'none', stroke: '#211e17', 'stroke-width': 0.35 }));
    drawLabel(svg, -23, 16.7, '10 m');
    return svg;
}

const printButton = document.getElementById('print-sheets');
if (printButton) {
    const { camps, limitZone, officialZones } = document.body.dataset;
    const campFeatures = (readJson(camps) ?? []).map(camp => ({
        name: camp.name, feature: featureOf(readJson(camp.geoJson)),
    }));
    const boundaryFeatures = featuresOf(readJson(limitZone));
    const zoneFeatures = featuresOf(readJson(officialZones));
    const sheets = [...document.querySelectorAll('.sheet')].map(sheet => ({
        sheet, placement: readJson(sheet.dataset.placement),
    }));
    const polygons = sheets.map(row => row.placement).filter(placement => placement?.geometry?.type === 'Polygon');

    for (const { sheet, placement } of sheets) {
        const center = [placement?.properties?.center_lng, placement?.properties?.center_lat];
        if (!isPosition(center)) continue;

        const [longitude, latitude] = center;
        sheet.querySelector('.coordinates').textContent = latitude.toFixed(6) + ', ' + longitude.toFixed(6);
        if (placement.geometry?.type !== 'Polygon' || !Array.isArray(placement.geometry.coordinates?.[0])) continue;

        sheet.querySelector('.map').replaceChildren(drawMap(
            center, placement, polygons, campFeatures, boundaryFeatures, zoneFeatures));
        sheet.querySelector('figcaption').hidden = false;
    }

    printButton.addEventListener('click', () => window.print());
    printButton.disabled = false;
}
