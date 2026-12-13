const assert = require('node:assert/strict');
const { test } = require('node:test');
const { readFileSync } = require('node:fs');
const { resolve } = require('node:path');
const vm = require('node:vm');

const source = readFileSync(resolve(__dirname, '../../../src/Humans.Web/wwwroot/js/site.js'), 'utf8');
const script = source.slice(source.indexOf('// Notification bell popup'), source.indexOf('// Show a Bootstrap toast'));
const flush = () => new Promise(done => setImmediate(done));

function page(outcome) {
    let reloaded = false, badge = 2, unread = 2;
    let bellClick, markClick, completePost, requests = 0, badgeRemoved = false;
    const errors = [];
    const mark = {
        disabled: false, focus() {},
        getAttribute: name => name === 'data-error' ? 'Update failed' : null,
        closest: () => ({ action: '/Notifications/MarkAllRead' }),
        addEventListener: (_, handler) => { markClick = handler; },
    };
    const bell = {
        focus() {}, setAttribute() {}, getAttribute: () => 'Load failed',
        querySelector: () => badgeRemoved ? null : { remove: () => { badgeRemoved = true; } },
        addEventListener: (_, handler) => { bellClick = handler; },
    };
    const popup = {
        style: {}, addEventListener() {},
        querySelectorAll: selector => selector === '[data-mark-read]' || selector.startsWith('a, button') ? [mark] : [],
    };
    const elements = {
        notificationBellWrapper: { contains: () => true },
        notificationBellBtn: bell, notificationPopup: popup,
        notificationPopupContent: { innerHTML: '' },
        notificationBadge: { replaceChildren(value) { badge = value; } },
        notificationPopupBadge: { get content() { return unread; } },
    };
    vm.runInNewContext(script, {
        document: { getElementById: id => elements[id] ?? null, addEventListener() {} },
        window: { location: { reload() { reloaded = true; } } },
        FormData: class {},
        showToast: message => errors.push(message),
        fetch: async (url, options) => {
            if (url === '/Notifications/Popup') return { ok: true, text: async () => '<p>Popup</p>' };
            requests++;
            assert.equal(options.method, 'POST');
            if (outcome === 'redirect' && options.redirect === 'error') throw new TypeError('redirect blocked');
            if (outcome === 'offline') throw new TypeError('offline');
            if (outcome === 'deferred') return new Promise(done => { completePost = done; });
            return { ok: outcome !== '503', status: outcome === '503' ? 503 : 200 };
        },
    });
    return {
        mark, errors, popup, reloaded: () => reloaded,
        count: () => badge, serverCount: value => { unread = value; },
        badgeRemoved: () => badgeRemoved, requests: () => requests,
        toggle: async () => { bellClick({ stopPropagation() {} }); await flush(); },
        markRead: async () => { markClick({ preventDefault() {} }); await flush(); },
        complete: async () => { completePost({ ok: true, status: 200 }); await flush(); },
    };
}

for (const outcome of ['redirect', '503', 'offline']) {
    test(`mark-all-read ${outcome} preserves the badge and shows an error`, async () => {
        const ui = page(outcome);
        await ui.toggle();
        await ui.markRead();
        assert.equal(ui.badgeRemoved(), false);
        assert.equal(ui.popup.hidden, false);
        assert.deepEqual(ui.errors, ['Update failed']);
        assert.equal(ui.mark.disabled, false);
    });
}

test('successful mark-all-read refreshes the count from the server', async () => {
    const ui = page('success');
    await ui.toggle();
    ui.serverCount(1);
    await ui.markRead();
    assert.equal(ui.badgeRemoved(), false);
    assert.equal(ui.reloaded(), false);
    assert.equal(ui.count(), 1);
    assert.deepEqual(ui.errors, []);
    assert.equal(ui.mark.disabled, false);
});

test('mark-all-read blocks repeated clicks until the request finishes', async () => {
    const ui = page('success');
    await ui.toggle();
    await Promise.all([ui.markRead(), ui.markRead()]);
    assert.equal(ui.requests(), 1);
});

test('an earlier mark-all-read response does not close a reopened popup', async () => {
    const ui = page('deferred');
    await ui.toggle();
    await ui.markRead();
    await ui.toggle();
    await ui.toggle();
    ui.serverCount(0);
    await ui.complete();
    assert.equal(ui.count(), 0);
    assert.equal(ui.reloaded(), false);
    assert.equal(ui.badgeRemoved(), false);
    assert.equal(ui.popup.hidden, false);
});

test('completing a popup receipt on a form keeps the page and popup closed', async () => {
    const ui = page('deferred');
    await ui.toggle();
    await ui.markRead();
    await ui.toggle();
    ui.serverCount(0);
    await ui.complete();
    assert.equal(ui.count(), 0);
    assert.equal(ui.reloaded(), false);
    assert.equal(ui.popup.hidden, true);
});
