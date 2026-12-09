const assert = require('node:assert/strict');
const { test } = require('node:test');
const { readFileSync } = require('node:fs');
const { resolve } = require('node:path');
const vm = require('node:vm');

const site = readFileSync(resolve(__dirname, '../../../src/Humans.Web/wwwroot/js/site.js'), 'utf8');
const script = site.slice(site.indexOf('// Act-in-place tables'), site.indexOf('// Ties each validation message'));

const pageUrl = 'https://humans.test/Debug/WidgetGallery';

function page({ response, file = false, method = 'post', prevented = false, freshTable = true, carried = null,
    id = 'demo', position = 0, mine = 1, theirs = 1 } = {}) {
    let submit;
    const calls = { posts: 0, nativeSubmits: 0, navigations: [], toasts: [], appended: [], focused: null };
    const storage = new Map(carried ? [['humans:act-in-place-flash', carried]] : []);
    const tbody = { rows: [], innerHTML: '<tr><td>old</td></tr>', querySelectorAll: () => [] };
    const table = {
        id, tBodies: [tbody],
        deleteTFoot() {}, appendChild() {}, setAttribute() {},
        querySelector: () => null,
        closest: () => null,
        focus() { calls.focused = 'table'; },
    };
    const form = {
        method, target: '', action: `${pageUrl}/TableDemo/Approve`,
        closest: selector => selector === 'table[data-act-in-place]' ? table : null,
        querySelector: selector => file && selector.includes('file') ? {} : null,
        querySelectorAll: () => [],
        appendChild: input => calls.appended.push(input),
    };
    const submitter = {
        name: 'decision', value: 'approve', disabled: false,
        getAttribute: () => null, hasAttribute: () => false,
    };
    const alerts = [{ textContent: ' Approved Nova. ', classList: { contains: () => false } }];
    const fresh = { tagName: 'TABLE', tBodies: [{ innerHTML: '<tr><td>new</td></tr>' }], tFoot: null };
    const other = n => ({ tagName: 'TABLE', tBodies: [{ innerHTML: `<tr><td>other ${n}</td></tr>` }], tFoot: null });
    // Id-less act-in-place tables: this one sits at `position` among `mine`; the response has `theirs`.
    const mineTables = Array.from({ length: mine }, (_, i) => i === position ? table : {});
    const theirTables = Array.from({ length: theirs }, (_, i) => i === position ? fresh : other(i));
    const actInPlace = selector => selector === 'table[data-act-in-place]:not([id])';
    function FormElement() {}
    FormElement.prototype.submit = function () { calls.nativeSubmits++; };
    const context = {
        URL,
        Event: function (type) { this.type = type; },
        FormData: function () { this.append = () => {}; },
        HTMLFormElement: FormElement,
        DOMParser: function () {
            this.parseFromString = () => ({
                getElementById: wanted => freshTable && wanted === 'demo' ? fresh : null,
                querySelectorAll: selector => actInPlace(selector) ? theirTables : alerts,
            });
        },
        sessionStorage: {
            getItem: key => storage.get(key) ?? null,
            setItem: (key, value) => storage.set(key, value),
            removeItem: key => storage.delete(key),
        },
        window: { location: { pathname: '/Debug/WidgetGallery', search: '', href: pageUrl,
            assign: url => calls.navigations.push(url) } },
        document: {
            addEventListener: (_, handler) => { submit = handler; },
            createElement: () => ({}),
            querySelectorAll: selector => actInPlace(selector) ? mineTables : [],
            importNode: node => node,
        },
        showToast: (message, type) => calls.toasts.push([message, type]),
        Humans: {
            postForm: async () => {
                calls.posts++;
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
    return {
        calls, form, submitter, tbody, storage,
        submit: async () => {
            const event = { target: form, submitter, defaultPrevented: prevented, preventDefault() { this.defaultPrevented = true; } };
            submit(event);
            for (let i = 0; i < 5; i++) await new Promise(done => setImmediate(done));
            return event;
        },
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
    assert.equal(ui.submitter.disabled, false);
});

test('a redirect to another page navigates there and carries the alert over', async () => {
    const ui = page({ response: { url: 'https://humans.test/Elsewhere' } });
    await ui.submit();
    assert.deepEqual(ui.calls.navigations, ['https://humans.test/Elsewhere']);
    assert.equal(ui.calls.nativeSubmits, 0);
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
    assert.equal(ui.calls.nativeSubmits, 0);
});

test('an answer that did not redirect is re-sent natively with the submitter value', async () => {
    for (const response of [{ redirected: false, ok: false, status: 400 }, 'network']) {
        const ui = page({ response });
        await ui.submit();
        assert.equal(ui.calls.nativeSubmits, 1);
        assert.deepEqual(ui.calls.appended.map(input => [input.name, input.value]), [['decision', 'approve']]);
        assert.deepEqual(ui.calls.navigations, []);
    }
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
