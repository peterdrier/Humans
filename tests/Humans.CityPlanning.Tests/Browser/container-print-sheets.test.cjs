const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { resolve } = require('node:path');
const { test } = require('node:test');
const vm = require('node:vm');

const source = readFileSync(resolve(__dirname,
    '../../../src/Sections/Humans.CityPlanning/wwwroot/js/city-planning/container-map/print-sheets.js'), 'utf8')
    .replace(/^import[^\n]*;\s*$/gm, '');

function prepare(placements, layers = {}) {
    const sheets = placements.map(placement => {
        const elements = {
            '.coordinates': { textContent: 'Unavailable' },
            '.map': { replaceChildren(svg) { this.svg = svg; } },
            figcaption: { hidden: true },
        };
        return {
            dataset: { placement: JSON.stringify(placement) },
            querySelector: selector => elements[selector],
        };
    });
    let click;
    let printed = false;
    const printButton = { disabled: true, addEventListener(event, callback) { if (event === 'click') click = callback; } };
    vm.runInNewContext(source, {
        TRIANGLE_TIP_INDEX: 4,
        window: { print() { printed = true; } },
        document: {
            body: { dataset: layers },
            querySelectorAll: () => sheets,
            getElementById: () => printButton,
            createElementNS(namespace, tag) {
                return {
                    tag, attributes: {}, children: [],
                    setAttribute(name, value) { this.attributes[name] = value; },
                    append(child) { this.children.push(child); },
                };
            },
        },
    });
    return { sheets, printButton, print() { click(); return printed; } };
}

function sitePolygon(longitude, latitude) {
    const ring = [
        [longitude - 0.00002, latitude + 0.00001], [longitude - 0.00002, latitude - 0.00001],
        [longitude + 0.00002, latitude - 0.00001], [longitude + 0.00002, latitude - 0.000005],
        [longitude + 0.00003, latitude], [longitude + 0.00002, latitude + 0.000005],
        [longitude + 0.00002, latitude + 0.00001], [longitude - 0.00002, latitude + 0.00001],
    ];
    return {
        type: 'Feature', geometry: { type: 'Polygon', coordinates: [ring] },
        properties: { center_lng: longitude, center_lat: latitude },
    };
}

test('prints saved latitude then longitude', () => {
    const page = prepare([sitePolygon(0.315674, 41.234567)]);
    assert.equal(page.sheets[0].querySelector('.coordinates').textContent, '41.234567, 0.315674');
    assert.equal(page.printButton.disabled, false);
    assert.equal(page.print(), true);
});

test('draws local context and marks the door on a north-up crop', () => {
    const placement = sitePolygon(0.315674, 41.234567);
    const nearby = sitePolygon(0.3158, 41.234567);
    const farAway = sitePolygon(1, 42);
    const zone = { ...nearby, properties: { name: 'Road' } };
    const page = prepare([placement, nearby, farAway], {
        camps: JSON.stringify([{ name: 'Nearby camp', geoJson: JSON.stringify(nearby.geometry) }]),
        limitZone: JSON.stringify(nearby),
        officialZones: JSON.stringify({ type: 'FeatureCollection', features: [zone] }),
    });
    const map = page.sheets[0].querySelector('.map').svg;
    assert.equal(map.attributes.viewBox, '-32 -22 64 44');
    assert.equal(map.attributes.role, 'img');
    assert.deepEqual(map.children.filter(node => node.tag === 'text').map(node => node.textContent),
        ['Nearby camp', 'Road', 'N', '10 m']);
    const footprints = map.children.filter(node => ['#dedbd2', '#fbdf8b'].includes(node.attributes.fill));
    assert.deepEqual(footprints.map(node => node.attributes.fill), ['#dedbd2', '#fbdf8b']);
    const door = map.children.find(node => node.tag === 'circle');
    assert.ok(door.attributes.cx > 0);
    assert.equal(door.attributes.cy, 0);
    assert.equal(page.sheets[0].querySelector('figcaption').hidden, false);
});

test('invalid saved centres retain the unavailable state', () => {
    const invalid = sitePolygon(0.315674, 41.234567);
    invalid.properties.center_lat = 'unknown';
    const page = prepare([invalid]);
    assert.equal(page.sheets[0].querySelector('.coordinates').textContent, 'Unavailable');
    assert.equal(page.sheets[0].querySelector('.map').svg, undefined);
});
