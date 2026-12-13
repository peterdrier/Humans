const assert = require('node:assert/strict');
const { test } = require('node:test');
const { readFileSync } = require('node:fs');
const { resolve } = require('node:path');
const vm = require('node:vm');

const site = readFileSync(resolve(__dirname, '../../../src/Humans.Web/wwwroot/js/site.js'), 'utf8');
const script = site.slice(site.indexOf('// Act-in-place tables'), site.indexOf('// Ties each validation message'));

const pageUrl = 'https://humans.test/Development/Components';

function page({ response, file = false, method = 'post', prevented = false, freshTable = true, carried = null,
    id = 'demo', position = 0, mine = 1, theirs = 1, hash = '', server = false } = {}) {
    let submit;
    const calls = { posts: 0, navigations: [], reloads: 0, toasts: [], written: null, focused: null };
    const storage = new Map(carried ? [['humans:act-in-place-flash', carried]] : []);
    const tbody = { rows: [], innerHTML: '<tr><td>old</td></tr>', querySelectorAll: () => [] };
    const table = {
        id, tBodies: [tbody],
        deleteTFoot() {}, appendChild() {}, setAttribute() {},
        getAttribute: name => name === 'data-act-in-place' ? 'Outcome unknown' : null,
        querySelector: () => null,
        closest: () => null,
        focus() { calls.focused = 'table'; },
    };
    const makeForm = rowName => ({
        method, target: '', action: `${pageUrl}/TableDemo/Approve`, rowName,
        closest: selector => selector === 'table[data-act-in-place]' ? table : null,
        querySelector: selector => file && selector.includes('file') ? {} : null,
        querySelectorAll: selector => selector.includes('hidden') ? [{ name: 'name', value: rowName }] : [],
    });
    const makeSubmitter = () => ({
        name: 'decision', value: 'approve', disabled: false,
        getAttribute: () => null, hasAttribute: () => false,
    });
    const form = makeForm('Nova');
    const submitter = makeSubmitter();
    // server: a stateful toggle endpoint; each POST waits until the test releases it, and its
    // answer lists the approved rows at the moment the server handled it.
    const approved = new Set();
    const pending = [];
    const alerts = [{ textContent: ' Approved Nova. ', classList: { contains: () => false } }];
    const fresh = { tagName: 'TABLE', tBodies: [{ innerHTML: '<tr><td>new</td></tr>' }], tFoot: null };
    const other = n => ({ tagName: 'TABLE', tBodies: [{ innerHTML: `<tr><td>other ${n}</td></tr>` }], tFoot: null });
    // Id-less act-in-place tables: this one sits at `position` among `mine`; the response has `theirs`.
    const mineTables = Array.from({ length: mine }, (_, i) => i === position ? table : {});
    const theirTables = Array.from({ length: theirs }, (_, i) => i === position ? fresh : other(i));
    const actInPlace = selector => selector === 'table[data-act-in-place]:not([id])';
    const context = {
        URL,
        Event: function (type) { this.type = type; },
        FormData: function (f) { this.rowName = f.rowName; this.append = () => {}; },
        DOMParser: function () {
            this.parseFromString = html => ({
                getElementById: wanted => !freshTable || wanted !== 'demo' ? null
                    : server ? { ...fresh, tBodies: [{ innerHTML: html }] } : fresh,
                querySelectorAll: selector => actInPlace(selector) ? theirTables : alerts,
            });
        },
        sessionStorage: {
            getItem: key => storage.get(key) ?? null,
            setItem: (key, value) => storage.set(key, value),
            removeItem: key => storage.delete(key),
        },
        // A reload is recorded as a navigation to the page itself, plus a reload count.
        window: { location: { pathname: '/Development/Components', search: '', hash, href: pageUrl + hash,
            assign: url => calls.navigations.push(url),
            reload() { calls.reloads++; calls.navigations.push(pageUrl); } } },
        document: {
            addEventListener: (_, handler) => { submit = handler; },
            createElement: () => ({}),
            querySelectorAll: selector => actInPlace(selector) ? mineTables : [],
            importNode: node => node,
            open() { calls.written = ''; },
            write: html => { calls.written += html; },
            close() {},
        },
        showToast: (message, type) => calls.toasts.push([message, type]),
        Humans: {
            postForm: async (_, data) => {
                calls.posts++;
                if (server) {
                    await new Promise(done => pending.push(done));
                    approved.has(data.rowName) ? approved.delete(data.rowName) : approved.add(data.rowName);
                    const html = `approved:${[...approved].sort().join(',')}`;
                    return { ok: true, redirected: true, url: pageUrl,
                        headers: { get: () => 'text/html' }, text: async () => html };
                }
                if (response === 'network') throw new TypeError('offline');
                return {
                    ok: true, redirected: true, url: pageUrl,
                    headers: { get: () => 'text/html; charset=utf-8' },
                    text: async () => '<html></html>',
                    ...response,
                };
            },
        },
    };
    vm.createContext(context);
    vm.runInContext(script, context);
    const settle = async () => { for (let i = 0; i < 8; i++) await new Promise(done => setImmediate(done)); };
    const fire = async (target, by) => {
        const event = { target, submitter: by, defaultPrevented: prevented, preventDefault() { this.defaultPrevented = true; } };
        submit(event);
        await settle();
        return event;
    };
    return {
        calls, form, submitter, tbody, storage,
        submit: () => fire(form, submitter),
        submitRow: rowName => fire(makeForm(rowName), makeSubmitter()),
        release: async () => { pending.shift()(); await settle(); },
        pendingCount: () => pending.length,
    };
}

test('a redirect back to the same page swaps the rows in place and toasts the alert', async () => {
    const ui = page();
    const event = await ui.submit();
    assert.equal(event.defaultPrevented, true);
    assert.equal(ui.tbody.innerHTML, '<tr><td>new</td></tr>');
    assert.deepEqual(ui.calls.toasts, [['Approved Nova.', 'success']]);
    assert.deepEqual(ui.calls.navigations, []);
    assert.equal(ui.calls.focused, 'table');
});

test('a redirect to another page navigates there and carries the alert over', async () => {
    const ui = page({ response: { url: 'https://humans.test/Elsewhere' } });
    await ui.submit();
    assert.deepEqual(ui.calls.navigations, ['https://humans.test/Elsewhere']);
    assert.equal(ui.calls.posts, 1);
    assert.deepEqual(JSON.parse(ui.storage.get('humans:act-in-place-flash')),
        [{ message: 'Approved Nova.', type: 'success' }]);
});

test('a response without the table navigates instead of swapping', async () => {
    const ui = page({ freshTable: false });
    await ui.submit();
    assert.equal(ui.tbody.innerHTML, '<tr><td>old</td></tr>');
    assert.deepEqual(ui.calls.navigations, [pageUrl]);
});

test('an error page after the redirect navigates to it without re-posting', async () => {
    const ui = page({ response: { ok: false, status: 500 } });
    await ui.submit();
    assert.deepEqual(ui.calls.navigations, [pageUrl]);
    assert.equal(ui.calls.posts, 1);
});

test('an answer that did not redirect is rendered as it came, never re-posted', async () => {
    const ui = page({ response: { redirected: false, ok: false, status: 400, text: async () => '<p>Bad request</p>' } });
    await ui.submit();
    assert.equal(ui.calls.posts, 1);
    assert.equal(ui.calls.written, '<p>Bad request</p>');
    assert.deepEqual(ui.calls.navigations, []);
});

test('a network failure reloads the page with an unknown-outcome toast, never re-posting', async () => {
    const ui = page({ response: 'network' });
    await ui.submit();
    assert.equal(ui.calls.posts, 1);
    assert.deepEqual(ui.calls.navigations, [pageUrl]);
    assert.deepEqual(JSON.parse(ui.storage.get('humans:act-in-place-flash')),
        [{ message: 'Outcome unknown', type: 'danger' }]);
});

test('a non-HTML answer that did not redirect reloads instead of re-posting', async () => {
    const ui = page({ response: { redirected: false, headers: { get: () => 'application/pdf' } } });
    await ui.submit();
    assert.equal(ui.calls.posts, 1);
    assert.equal(ui.calls.written, null);
    assert.deepEqual(ui.calls.navigations, [pageUrl]);
});

test('declined confirms, GET forms and file uploads are left to the browser', async () => {
    for (const options of [{ prevented: true }, { method: 'get' }, { file: true }]) {
        const ui = page(options);
        const event = await ui.submit();
        assert.equal(ui.calls.posts, 0);
        assert.equal(event.defaultPrevented, options.prevented === true);
    }
});

test('alerts carried over a fallback navigation show once on the next page', () => {
    const ui = page({ carried: JSON.stringify([{ message: 'No demo row called x.', type: 'danger' }]) });
    assert.deepEqual(ui.calls.toasts, [['No demo row called x.', 'danger']]);
    assert.equal(ui.storage.size, 0);
});

test('a table without an id swaps with the table at the same position in the response', async () => {
    const ui = page({ id: '', position: 1, mine: 3, theirs: 3 });
    await ui.submit();
    assert.equal(ui.tbody.innerHTML, '<tr><td>new</td></tr>');
    assert.deepEqual(ui.calls.navigations, []);
});

test('a table without an id navigates when the response has a different number of tables', async () => {
    const ui = page({ id: '', position: 0, mine: 2, theirs: 1 });
    await ui.submit();
    assert.equal(ui.tbody.innerHTML, '<tr><td>old</td></tr>');
    assert.deepEqual(ui.calls.navigations, [pageUrl]);
});

test('recovery on a URL with a fragment truly reloads instead of jumping to the fragment', async () => {
    for (const response of ['network', { freshTable: false }]) {
        const ui = response === 'network'
            ? page({ response, hash: '#wg-tables' })
            : page({ ...response, hash: '#wg-tables' });
        await ui.submit();
        assert.equal(ui.calls.reloads, 1);
        assert.deepEqual(ui.calls.navigations, [pageUrl]);
        assert.equal(ui.calls.posts, 1);
    }
});

test('two quick submits on different rows run one at a time and both take effect once', async () => {
    const ui = page({ server: true });
    await ui.submitRow('Nova');
    await ui.submitRow('Dusty');
    assert.equal(ui.calls.posts, 1);
    await ui.release();
    assert.equal(ui.tbody.innerHTML, 'approved:Nova');
    assert.equal(ui.calls.posts, 2);
    await ui.release();
    assert.equal(ui.tbody.innerHTML, 'approved:Dusty,Nova');
    assert.equal(ui.calls.posts, 2);
    assert.equal(ui.pendingCount(), 0);
});

test('a second submit of a row already waiting is not queued again', async () => {
    const ui = page({ server: true });
    await ui.submitRow('Nova');
    await ui.submitRow('Dusty');
    await ui.submitRow('Dusty');
    await ui.release();
    await ui.release();
    assert.equal(ui.calls.posts, 2);
    assert.equal(ui.tbody.innerHTML, 'approved:Dusty,Nova');
});

test('a fallback while actions are queued drops them unsent', async () => {
    const ui = page({ server: true, freshTable: false });
    await ui.submitRow('Nova');
    await ui.submitRow('Dusty');
    await ui.release();
    assert.equal(ui.calls.posts, 1);
    assert.deepEqual(ui.calls.navigations, [pageUrl]);
});

test('a form acted from a detail row keeps that detail row open after the swap', async () => {
    const ui = page();
    const detail = { id: 'table-detail-x-0', classList: new Set() };
    const toggle = {
        attributes: {}, setAttribute(name, value) { this.attributes[name] = value; },
        getAttribute: name => name === 'data-bs-target' ? '#table-detail-x-0' : null,
    };
    const button = { focus() { ui.calls.focused = 'button'; } };
    // The swapped-in rows still hold the acted form, inside its (collapsed) detail row.
    const sameForm = {
        action: ui.form.action,
        querySelectorAll: selector => selector.includes('hidden') ? [{ name: 'name', value: 'Nova' }] : [],
        querySelector: () => button,
        closest: selector => selector.includes('tr[data-table-detail]') ? detail : null,
    };
    ui.tbody.querySelectorAll = selector =>
        selector === 'form' ? [sameForm] : selector === '#table-detail-x-0' ? [detail] : [];
    ui.tbody.querySelector = selector => selector === '[aria-controls="table-detail-x-0"]' ? toggle : null;

    await ui.submit();
    assert.equal(ui.tbody.innerHTML, '<tr><td>new</td></tr>');
    assert.ok(detail.classList.has('show'));
    assert.equal(toggle.attributes['aria-expanded'], 'true');
    assert.equal(ui.calls.focused, 'button');
});

test('a form acted from a phone card detail cell reopens the whole card detail after the swap', async () => {
    const ui = page();
    const cell = { classList: new Set() };
    const detailRow = { classList: new Set() };
    const toggle = {
        attributes: {}, setAttribute(name, value) { this.attributes[name] = value; },
        getAttribute: name => name === 'data-bs-target' ? '.table-detail-x-0' : null,
    };
    const row = { querySelector: selector => selector.includes('.table-detail-toggle') ? toggle : null };
    cell.closest = selector => selector === 'tr' ? row : null;
    // The acted form sits in a collapsed detail cell; the toggle opens that cell and the detail row.
    const sameForm = {
        action: ui.form.action,
        querySelectorAll: selector => selector.includes('hidden') ? [{ name: 'name', value: 'Nova' }] : [],
        querySelector: () => ({ focus() {} }),
        closest: selector => selector.includes('td.collapse') ? cell : null,
    };
    ui.tbody.querySelectorAll = selector =>
        selector === 'form' ? [sameForm] : selector === '.table-detail-x-0' ? [cell, detailRow] : [];

    await ui.submit();
    assert.ok(cell.classList.has('show'));
    assert.ok(detailRow.classList.has('show'));
    assert.equal(toggle.attributes['aria-expanded'], 'true');
});
