const { test } = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { resolve } = require('node:path');
const vm = require('node:vm');

test('container fills resolve the map page theme', () => {
    const page = {}, layers = {};
    const tokens = { '--container-fill': '#123456', '--container-fill-selected': '#abcdef', '--h-border-light': '#ffffff' };
    const context = {
        document: { documentElement: {}, getElementById: () => page },
        getComputedStyle: element => ({ getPropertyValue: name => element === page ? tokens[name] : '' }),
        map: { addSource() {}, addLayer: layer => { layers[layer.id] = layer; } },
    };
    const source = readFileSync(resolve(__dirname,
        '../../../src/Sections/Humans.CityPlanning/wwwroot/js/city-planning/container-map/layers.js'), 'utf8')
        .replace(/^import[^\n]*;\s*$/gm, '').replaceAll('export ', '');
    vm.createContext(context); vm.runInContext(source + '\naddContainerLayers(map);', context);
    assert.equal(layers['containers-readonly-fill'].paint['fill-color'], '#123456');
    assert.equal(layers['containers-editable-fill'].paint['fill-color'], '#123456');
    assert.equal(layers['containers-active-fill'].paint['fill-color'], '#abcdef');
});
