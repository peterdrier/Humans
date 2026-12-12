const assert = require('node:assert/strict');
const { test } = require('node:test');
const { readFileSync } = require('node:fs');
const { resolve } = require('node:path');
const vm = require('node:vm');

const source = readFileSync(resolve(__dirname, '../../../src/Humans.Web/wwwroot/js/site.js'), 'utf8');
const script = source.slice(source.indexOf('// Notification bell popup'), source.indexOf('// Show a Bootstrap toast'));
const flush = () => new Promise(done => setImmediate(done));

function inbox(outcome) {
    const requests = [], errors = [];
    let reloads = 0, completePost;
    function button(action, ids) {
        const fields = new FormData();
        fields.append('__RequestVerificationToken', 'csrf');
        for (const id of ids) fields.append('selectedIds', id);
        return {
            disabled: false,
            closest: selector => selector === 'form' ? { action, fields } : null,
            getAttribute: name => name === 'data-error' ? 'Update failed' : null,
            addEventListener(event, handler) { this[event] = handler; },
        };
    }
    const buttons = {
        bulk: button('/Notifications/MarkAllRead', ['first', 'second']),
        single: button('/Notifications/MarkRead/first', []),
    };
    const elements = {
        notificationBellWrapper: {},
        notificationBellBtn: { addEventListener() {} },
        notificationPopup: { addEventListener() {} },
        notificationInboxBody: {
            querySelectorAll: selector => selector === '[data-mark-read]' ? Object.values(buttons) : [],
        },
    };
    vm.runInNewContext(script, {
        document: { getElementById: id => elements[id] ?? null, addEventListener() {} },
        window: { location: { reload() { reloads++; } } },
        FormData: class { constructor(form) { return form.fields; } },
        showToast: message => errors.push(message),
        fetch: async (url, options) => {
            requests.push({ url, ...options });
            if (outcome === 'redirect' && options.redirect === 'error') throw new TypeError('redirect blocked');
            if (outcome === 'offline') throw new TypeError('offline');
            if (outcome === 'deferred') return new Promise(done => { completePost = done; });
            return { ok: outcome !== '503', status: outcome === '503' ? 503 : 200 };
        },
    });
    return {
        errors, requests, buttons, reloads: () => reloads,
        click: async kind => { buttons[kind].click({ preventDefault() {} }); await flush(); },
        complete: async () => { completePost({ ok: true, status: 200 }); await flush(); },
    };
}

for (const action of ['bulk', 'single']) {
    for (const outcome of ['redirect', '503', 'offline']) {
        test(`inbox ${action} mark read on ${outcome} keeps the page and allows retry`, async () => {
            const ui = inbox(outcome);
            await ui.click(action);
            assert.equal(ui.reloads(), 0);
            assert.deepEqual(ui.errors, ['Update failed']);
            assert.equal(ui.buttons.bulk.disabled, false);
            assert.equal(ui.buttons.single.disabled, false);
        });
    }

    test(`inbox ${action} mark read submits only the rendered form and refreshes the current filter`, async () => {
        const ui = inbox('success');
        await ui.click(action);
        assert.equal(ui.requests.length, 1);
        const request = ui.requests[0];
        assert.equal(request.method, 'POST');
        assert.equal(request.headers['X-Requested-With'], 'XMLHttpRequest');
        assert.equal(request.url, action === 'bulk' ? '/Notifications/MarkAllRead' : '/Notifications/MarkRead/first');
        assert.equal(request.body.get('__RequestVerificationToken'), 'csrf');
        assert.deepEqual(request.body.getAll('selectedIds'), action === 'bulk' ? ['first', 'second'] : []);
        assert.equal(ui.reloads(), 1);
        assert.deepEqual(ui.errors, []);
    });
}

test('a pending bulk acknowledgement prevents repeated and overlapping submissions', async () => {
    const ui = inbox('deferred');
    await ui.click('bulk');
    assert.equal(ui.buttons.bulk.disabled, true);
    assert.equal(ui.buttons.single.disabled, true);
    await ui.click('bulk');
    await ui.click('single');
    assert.equal(ui.requests.length, 1);
    assert.equal(ui.reloads(), 0);
    await ui.complete();
    assert.equal(ui.reloads(), 1);
    assert.equal(ui.buttons.bulk.disabled, false);
    assert.equal(ui.buttons.single.disabled, false);
});
