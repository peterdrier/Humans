// Retyping the place label (data-place-input) clears the pin so the server geocodes the new label instead of keeping
// stale coordinates.

const OSM_TILES = 'https://tile.openstreetmap.org/{z}/{x}/{y}.png';

const el = document.getElementById('pick-map');
if (el) init(el).catch(err => console.error('Rideshare point picker init failed:', err));

async function init(el) {
    const latInput = document.getElementById(el.dataset.latInput);
    const lngInput = document.getElementById(el.dataset.lngInput);
    let marker = null;

    const placeInput = document.getElementById(el.dataset.placeInput);
    if (placeInput) {
        const clearPoint = () => {
            latInput.value = '';
            lngInput.value = '';
            if (marker) { marker.remove(); marker = null; }
        };
        placeInput.addEventListener('input', clearPoint);
        placeInput.addEventListener('change', clearPoint);
    }

    const initial = readPoint(latInput, lngInput);

    // Loaded after the place input is wired: a failed load must not leave stale coordinates behind.
    const maplibregl = await import('/lib/maplibre-gl/6.22.0/maplibre-gl.mjs');
    const map = new maplibregl.Map({
        container: el,
        style: {
            version: 8,
            sources: { osm: { type: 'raster', tiles: [OSM_TILES], tileSize: 256, maxzoom: 19, attribution: '© OpenStreetMap contributors' } },
            layers: [{ id: 'osm', type: 'raster', source: 'osm' }],
        },
        center: initial ? [initial.lng, initial.lat] : [8, 46],
        zoom: initial ? 8 : 4,
    });
    map.addControl(new maplibregl.NavigationControl(), 'top-right');

    const place = (lng, lat) => {
        if (!marker) marker = new maplibregl.Marker({ color: '#0d6efd' }).setLngLat([lng, lat]).addTo(map);
        else marker.setLngLat([lng, lat]);
    };
    if (initial) place(initial.lng, initial.lat);

    map.on('click', e => {
        const { lng, lat } = e.lngLat.wrap();
        latInput.value = lat.toFixed(5);
        lngInput.value = lng.toFixed(5);
        place(lng, lat);
    });

    const onEdit = () => {
        const p = readPoint(latInput, lngInput);
        if (p) { place(p.lng, p.lat); map.easeTo({ center: [p.lng, p.lat] }); }
        else if (marker) { marker.remove(); marker = null; }
    };
    latInput.addEventListener('change', onEdit);
    lngInput.addEventListener('change', onEdit);
}

function readPoint(latInput, lngInput) {
    const lat = parseFloat(latInput.value);
    const lng = parseFloat(lngInput.value);
    return Number.isFinite(lat) && Number.isFinite(lng)
        && lat >= -90 && lat <= 90 && lng >= -180 && lng <= 180 ? { lat, lng } : null;
}
