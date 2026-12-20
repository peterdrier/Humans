// Shows official zones and camps always; containers and camp limits are togglable.

import * as maplibregl from '/lib/maplibre-gl/6.22.0/maplibre-gl.mjs';
import { CONFIG } from './config.js';
import { parseCampFeature } from './shared/camp-geometry.js';
import { loadContainers } from './container-map/api.js';
import { initMeasure, wireMeasureButtons } from './shared/measure.js';
import { addOfficialZonesLayers } from './shared/official-zones-layer.js';
import { SOUND_ZONE_FILL_EXPR, SOUND_ZONE_LINE_EXPR } from './shared/sound-zone-colors.js';

const LAYER_GROUPS = {
    containers:  ['containers-fill', 'containers-active-fill', 'containers-labels'],
    campLimits:  [], // populated after limit zone is added
};

async function init() {
    const map = new maplibregl.Map({
        container: 'map',
        style: {
            version: 8,
            sources: { esri: { type: 'raster', tiles: [CONFIG.ESRI_TILES], tileSize: 256, maxzoom: 19, attribution: '© Esri' } },
            layers:  [{ id: 'esri-layer', type: 'raster', source: 'esri' }],
        },
        bounds: CONFIG.MAP_BOUNDS,
    });

    await new Promise(resolve => map.on('load', resolve));
    initMeasure(map);
    wireMeasureButtons();

    const stateResponse = await fetch('/api/city-planning/state');
    if (!stateResponse.ok) throw new Error(`Failed to load map state: ${stateResponse.status}`);
    const state = await stateResponse.json();

    addOfficialZonesLayers(map, state.officialZonesGeoJson);

    const campFeatures = (state.campPolygons ?? [])
        .filter(p => p.geoJson)
        .map(p => {
            const f = parseCampFeature(p.geoJson);
            if (!f.properties) f.properties = {};
            f.properties.campName  = p.campName;
            f.properties.soundZone = p.soundZone;
            return f;
        });

    map.addSource('camp-polygons', { type: 'geojson', data: { type: 'FeatureCollection', features: campFeatures } });
    map.addLayer({
        id: 'camp-polygons-fill', type: 'fill', source: 'camp-polygons',
        paint: { 'fill-color': SOUND_ZONE_FILL_EXPR, 'fill-opacity': 0.25 },
    });
    map.addLayer({
        id: 'camp-polygons-outline', type: 'line', source: 'camp-polygons',
        paint: { 'line-color': SOUND_ZONE_LINE_EXPR, 'line-width': 1.5 },
    });
    map.addLayer({
        id: 'camp-polygons-labels', type: 'symbol', source: 'camp-polygons',
        layout: { 'text-field': ['get', 'campName'], 'text-size': 12, 'text-anchor': 'center', 'text-allow-overlap': false },
        paint: { 'text-color': '#000000', 'text-halo-color': '#ffffff', 'text-halo-width': 2 },
    });

    if (state.limitZoneGeoJson) {
        let limitData = JSON.parse(state.limitZoneGeoJson);
        if (limitData.type === 'Feature') limitData = { type: 'FeatureCollection', features: [limitData] };
        map.addSource('limit-zone', { type: 'geojson', data: limitData });
        map.addLayer({ id: 'limit-zone-fill', type: 'fill', source: 'limit-zone', layout: { visibility: 'none' }, paint: { 'fill-color': '#ffffff', 'fill-opacity': 0.06 } });
        map.addLayer({ id: 'limit-zone-line', type: 'line', source: 'limit-zone', layout: { visibility: 'none' }, paint: { 'line-color': '#ffffff', 'line-width': 2, 'line-dasharray': [4, 2] } });
        LAYER_GROUPS.campLimits = ['limit-zone-fill', 'limit-zone-line'];
    }

    wireToggle('toggle-camp-limits', LAYER_GROUPS.campLimits, map);

    const css = v => getComputedStyle(document.getElementById('map-page')).getPropertyValue(v).trim();
    const containerColor = css('--container-fill') || '#8b7355';

    const containersResp = await loadContainers(CONFIG.EVENT_ID);
    const placedFeatures = containersResp
        .filter(c => c.locationGeoJson)
        .map(c => {
            const f = JSON.parse(c.locationGeoJson);
            if (!f.properties) f.properties = {};
            f.properties.name = c.name;
            return f;
        });

    map.addSource('containers', { type: 'geojson', data: { type: 'FeatureCollection', features: placedFeatures } });
    map.addLayer({ id: 'containers-fill', type: 'fill', source: 'containers', layout: { visibility: 'none' }, paint: { 'fill-color': containerColor, 'fill-opacity': 0.7 } });
    map.addLayer({
        id: 'containers-labels', type: 'symbol', source: 'containers',
        minzoom: 17,
        layout: { visibility: 'none', 'text-field': ['get', 'name'], 'text-size': 10, 'text-anchor': 'center', 'text-allow-overlap': false },
        paint: { 'text-color': '#ffffff', 'text-halo-color': '#000000', 'text-halo-width': 1 },
    });

    wireToggle('toggle-containers', LAYER_GROUPS.containers, map);
}

function wireToggle(btnId, layerIds, map) {
    const btn = document.getElementById(btnId);
    if (!btn || layerIds.length === 0) {
        if (btn) btn.disabled = true;
        return;
    }
    btn.disabled = false;
    let visible = false;
    btn.addEventListener('click', () => {
        visible = !visible;
        const v = visible ? 'visible' : 'none';
        layerIds.forEach(id => { if (map.getLayer(id)) map.setLayoutProperty(id, 'visibility', v); });
        btn.classList.toggle('active', visible);
        btn.setAttribute('aria-pressed', String(visible));
    });
}

init().catch(err => console.error('Overview map init failed:', err));
