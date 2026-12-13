const assert = require('node:assert/strict');
const { test } = require('node:test');
const { readFileSync } = require('node:fs');
const { resolve } = require('node:path');
const vm = require('node:vm');

const site = readFileSync(resolve(__dirname, '../../../src/Humans.Web/wwwroot/js/site.js'), 'utf8');
const script = site.slice(site.indexOf('// Declarative client-side table filtering'), site.indexOf('// Timezone detection'));

// A tbody row as site.js reads it; siblings() links rows to their neighbours, as the DOM does.
function row(text, attributes = []) {
    return { cells: [{ dataset: {}, textContent: text }], textContent: text, style: {},
        hasAttribute: name => attributes.includes(name) };
}

function siblings(rows) {
    for (const r of rows) {
        Object.defineProperties(r, {
            nextElementSibling: { get: () => rows[rows.indexOf(r) + 1] ?? null },
            previousElementSibling: { get: () => rows[rows.indexOf(r) - 1] ?? null },
        });
    }
    return rows;
}

function selectFilter(rows, noMatches = { hidden: true }, search = null) {
    const input = {
        tagName: 'SELECT', dataset: { filterCol: '0' }, options: [{ value: '', textContent: 'All' }],
        value: '',
        appendChild(option) { this.options.push(option); },
        addEventListener(event, handler) { this[event] = handler; },
    };
    const table = { tBodies: [{ rows }] };
    const root = {
        querySelector(selector) {
            if (selector === 'table') return table;
            if (selector === ':scope > [data-table-no-matches]') return noMatches;
            return search;
        },
        querySelectorAll() { return [input]; },
    };
    const context = {
        document: { querySelectorAll: () => [root], createElement: () => ({}) },
        setTimeout(handler) { handler(); }, clearTimeout() {},
    };
    vm.createContext(context);
    vm.runInContext(script, context);
    return input;
}

test('dropdown filters retain labels that match object properties and filter their rows', () => {
    const labels = ['Operations', 'constructor', 'constructor', 'toString', '__proto__', '', '—'];
    const rows = siblings(labels.map(text => row(text)));
    const input = selectFilter(rows);

    assert.deepEqual(input.options.map(option => option.value),
        ['', 'Operations', 'constructor', 'toString', '__proto__']);
    input.value = 'constructor';
    input.change();
    assert.deepEqual(rows.filter(row => row.style.display !== 'none').map(row => row.textContent),
        ['constructor', 'constructor']);
});

test('filtering hides detail rows with their row and headings whose rows are all hidden', () => {
    const rows = siblings([
        row('Group A', ['data-table-group']), row('Alpha'), row('Alpha note', ['data-table-detail']),
        row('Group B', ['data-table-group']), row('Beta'),
    ]);
    const input = selectFilter(rows);

    assert.deepEqual(input.options.map(option => option.value), ['', 'Alpha', 'Beta']);
    input.value = 'Beta';
    input.change();
    assert.deepEqual(rows.filter(r => r.style.display !== 'none').map(r => r.textContent), ['Group B', 'Beta']);
});

test('no-match feedback follows column filters without treating helpers as matches', () => {
    const rows = siblings([
        row('Group', ['data-table-group']), row('Alpha'), row('Note', ['data-table-detail']),
    ]);
    const noMatches = { hidden: true };
    const input = selectFilter(rows, noMatches);
    input.value = 'Beta';
    input.change();
    assert.equal(noMatches.hidden, false);
    assert.ok(rows.every(r => r.style.display === 'none'));
    input.value = 'Alpha';
    input.change();
    assert.equal(noMatches.hidden, true);
    assert.ok(rows.every(r => r.style.display !== 'none'));
});

test('search and column filters jointly control no-match feedback and recover when cleared', () => {
    const rows = siblings([row('Alpha'), row('Beta')]);
    const noMatches = { hidden: true };
    const search = { value: '', addEventListener(event, handler) { this[event] = handler; } };
    const input = selectFilter(rows, noMatches, search);
    search.value = 'unknown';
    search.input();
    assert.equal(noMatches.hidden, false);
    search.value = 'Alpha';
    search.input();
    assert.equal(noMatches.hidden, true);
    input.value = 'Beta';
    input.change();
    assert.equal(noMatches.hidden, false);
    search.value = '';
    search.input();
    assert.equal(noMatches.hidden, true);
    input.value = '';
    input.change();
    assert.equal(rows.filter(r => r.style.display !== 'none').length, 2);
});

test('filtering an empty dataset preserves its original empty message', () => {
    const empty = row('No bookings yet', ['data-table-empty']);
    const noMatches = { hidden: true };
    const input = selectFilter(siblings([empty]), noMatches);
    assert.deepEqual(input.options.map(option => option.value), ['']);
    input.value = 'Alpha';
    input.change();
    assert.notEqual(empty.style.display, 'none');
    assert.equal(noMatches.hidden, true);
});

function sortValues(values, sortType = 'auto', nestedValues = []) {
    const rows = siblings(values.map(value => typeof value === 'string' ? row(value) : value));
    const nestedRows = siblings(nestedValues.map(textContent => row(textContent)));
    const nestedBody = { rows: nestedRows };
    const tbody = {
        rows,
        querySelectorAll() { return [...this.rows, ...nestedBody.rows]; },
        appendChild(row) {
            const previousRows = this.rows.includes(row) ? this.rows : nestedBody.rows;
            previousRows.splice(previousRows.indexOf(row), 1);
            this.rows.push(row);
        },
    };
    const attributes = {};
    const header = {
        dataset: { sortCol: '0', sortType }, classList: { add() {}, remove() {} },
        getAttribute(name) { return attributes[name]; },
        setAttribute(name, value) { attributes[name] = value; },
        removeAttribute(name) { delete attributes[name]; },
        querySelector() { return null; },
        firstChild: null,
        children: [],
        appendChild(child) { this.children.push(child); },
    };
    const button = runSorting(header, tbody);
    button.click();
    const ascending = tbody.rows.map(row => row.cells[0].textContent);
    button.click();
    return { ascending, descending: tbody.rows.map(row => row.cells[0].textContent),
        nested: nestedBody.rows.map(row => row.cells[0].textContent) };
}

function runSorting(header, tbody) {
    let button;
    const table = { tBodies: [tbody], querySelectorAll: () => [header] };
    const context = { document: {
        querySelectorAll: () => [table],
        createElement: () => (button = { appendChild() {}, addEventListener(event, handler) { this[event] = handler; } }),
    } };
    vm.createContext(context);
    const sortingScript = site.slice(site.indexOf('// Declarative client-side table sorting'),
        site.indexOf('// Declarative client-side table filtering'));
    vm.runInContext(sortingScript, context);
    return button;
}

test('sortable headers stay column headers and sort from a button inside them', () => {
    const attributes = {};
    const header = {
        dataset: { sortCol: '0' }, classList: { add() {}, remove() {} },
        getAttribute(name) { return attributes[name]; },
        setAttribute(name, value) { attributes[name] = value; },
        removeAttribute(name) { delete attributes[name]; },
        querySelector() { return null; },
        firstChild: null,
        children: [],
        appendChild(child) { this.children.push(child); },
    };
    const button = runSorting(header, { rows: [], querySelectorAll: () => [], appendChild() {} });
    assert.equal(attributes.role, undefined);
    assert.deepEqual(header.children, [button]);
    assert.equal(button.type, 'button');
    button.click();
    assert.equal(attributes['aria-sort'], 'ascending');
});

test('auto sorting compares complete labels rather than their numeric prefixes', () => {
    const labels = ['10 Blue', '2 Blue', '2 Amber', '1 Red'];
    const expected = [...labels].sort((a, b) => a.localeCompare(b));
    const result = sortValues(labels);
    assert.deepEqual(result.ascending, expected);
    assert.deepEqual(result.descending, [...expected].reverse());
});

test('auto and explicit numeric sorting compare complete numeric values numerically', () => {
    for (const sortType of ['auto', 'number']) {
        const result = sortValues(['10.5', '2', '-1', '€1,000.00'], sortType);
        assert.deepEqual(result.ascending, ['-1', '2', '10.5', '€1,000.00']);
        assert.deepEqual(result.descending, ['€1,000.00', '10.5', '2', '-1']);
    }
});


test('mixed text and numeric labels use one text ordering for the whole column', () => {
    const labels = ['2', '10', '1 Red'];
    const expected = [...labels].sort((a, b) => a.localeCompare(b));
    const result = sortValues(labels);
    assert.deepEqual(result.ascending, expected);
    assert.deepEqual(result.descending, [...expected].reverse());
});

function clickRow(overrides = {}, interactive = null) {
    let click;
    const row = { getAttribute: () => '/Governance/BoardVoting/application-1' };
    const context = {
        window: { location: '/Governance/BoardVoting' },
        document: { addEventListener(event, handler) { click = handler; } },
    };
    vm.createContext(context);
    vm.runInContext(site.slice(site.indexOf('// Clickable table rows'),
        site.indexOf('// Declarative client-side table sorting')), context);
    click({ button: 0, target: {
        closest(selector) {
            if (selector === 'tr[data-href]') return row;
            return selector.split(',').some(part => part.trim() === interactive) ? {} : null;
        },
    }, ...overrides });
    return context.window.location;
}

test('ordinary clicks on row content navigate to the row destination', () => {
    assert.equal(clickRow(), '/Governance/BoardVoting/application-1');
});

test('links and controls inside a clickable row retain their own action', () => {
    for (const selector of ['a', 'button', 'input', 'select', 'textarea', 'label', 'summary',
        '[role="button"]', '[role="link"]', '[contenteditable]']) {
        assert.equal(clickRow({}, selector), '/Governance/BoardVoting');
    }
    assert.equal(clickRow({ ctrlKey: true }, 'a'), '/Governance/BoardVoting');
});

test('row navigation ignores handled clicks, modifiers and non-primary buttons', () => {
    for (const overrides of [
        { defaultPrevented: true }, { ctrlKey: true }, { metaKey: true },
        { shiftKey: true }, { altKey: true }, { button: 1 },
    ]) {
        assert.equal(clickRow(overrides), '/Governance/BoardVoting');
    }
});

test('sorting outer rows preserves table rows inside Markdown descriptions', () => {
    const result = sortValues(['Zulu', 'Alpha'], 'auto', ['Item', 'Value', 'A', '1']);
    assert.deepEqual(result.ascending, ['Alpha', 'Zulu']);
    assert.deepEqual(result.descending, ['Zulu', 'Alpha']);
    assert.deepEqual(result.nested, ['Item', 'Value', 'A', '1']);
});

test('sorting keeps each detail row directly under its row', () => {
    const result = sortValues(['Zulu', row('Zulu note', ['data-table-detail']), 'Alpha']);
    assert.deepEqual(result.ascending, ['Alpha', 'Zulu', 'Zulu note']);
    assert.deepEqual(result.descending, ['Zulu', 'Zulu note', 'Alpha']);
});
