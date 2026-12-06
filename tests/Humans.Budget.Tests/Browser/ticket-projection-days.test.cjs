const assert = require('node:assert/strict');
const { test } = require('node:test');
const { readFileSync } = require('node:fs');
const { resolve } = require('node:path');
const vm = require('node:vm');

const view = readFileSync(resolve(__dirname,
    '../../../src/Sections/Humans.Budget/Views/BudgetAdmin/YearDetail.cshtml'), 'utf8');
const script = [...view.matchAll(/<script>([\s\S]*?)<\/script>/g)]
    .find(match => match[1].includes('var actualSold = @actualTicketsSold;'))[1]
    .replace('var actualSold = @actualTicketsSold;', 'var actualSold = 100;');

function editor(now, values = {}) {
    class FixedDate extends Date {
        constructor(...args) { super(...(args.length ? args : [now])); }
    }
    const elements = {
        'proj-dailySalesRate': { value: '10' }, 'proj-totalTickets': { value: '' },
        'proj-startDate': { value: '2026-01-01' }, 'proj-eventDate': { value: '2026-03-30' },
        'proj-ticketBreakdown': { innerHTML: '' },
        initialSalesCount: { value: '0' }, averageTicketPrice: { value: '50' },
    };
    for (const [key, value] of Object.entries(values)) elements[key].value = value;
    for (const element of Object.values(elements)) {
        element.addEventListener = (event, handler) => { element[event] = handler; };
    }
    elements['proj-dailySalesRate'].form = { elements: { namedItem: name => elements[name] } };
    vm.runInNewContext(script, { Date: FixedDate,
        document: { getElementById: id => elements[id] } });
    return elements;
}

for (const [now, startDate, eventDate, rate, burst, tickets] of [
    ['2026-03-28T12:00:00Z', '2026-01-01', '2026-03-30', '10', '0', 80],
    ['2026-03-28T23:30:00Z', '2026-01-01', '2026-03-30', '10', '0', 80],
    ['2026-03-10T12:00:00Z', '2026-01-01', '2026-03-13', '10', '0', 50],
    ['2026-03-28T12:00:00Z', '2026-01-01', '2026-03-27', '10', '0', 0],
    ['2026-03-17T12:00:00Z', '2026-03-22', '2026-04-15', '5', '12', 137],
    ['2026-03-17T12:00:00Z', '2026-03-16', '2026-03-20', '0.5', '0', 2],
    ['2026-03-17T12:00:00Z', '2026-03-22', '2026-04-15', '0', '12', 16],
    ['2026-03-17T12:00:00Z', '2026-03-22', '2026-03-20', '5', '12', 0],
]) {
    test(`projection matches saved weeks for ${startDate} to ${eventDate} at ${rate}/day`, () => {
        const previousTimezone = process.env.TZ;
        process.env.TZ = 'Europe/Madrid';
        try {
            const elements = editor(now, { 'proj-startDate': startDate, 'proj-eventDate': eventDate,
                'proj-dailySalesRate': rate, initialSalesCount: burst });
            elements['proj-dailySalesRate'].input.call(elements['proj-dailySalesRate']);
            assert.equal(elements['proj-totalTickets'].value, 100 + tickets);
            assert.ok(elements['proj-ticketBreakdown'].innerHTML.includes(`<strong>${tickets}</strong>`));
        } finally {
            if (previousTimezone === undefined) delete process.env.TZ;
            else process.env.TZ = previousTimezone;
        }
    });
}

test('changing the launch date recalculates the target', () => {
    const elements = editor('2026-03-17T12:00:00Z', { 'proj-eventDate': '2026-03-29' });
    elements['proj-startDate'].value = '2026-03-25';
    elements['proj-startDate'].change();
    assert.equal(elements['proj-totalTickets'].value, 150);
    elements.initialSalesCount.value = '12';
    elements.initialSalesCount.input();
    assert.equal(elements['proj-totalTickets'].value, 162);
});

test('a zero price suppresses the projection until priced', () => {
    const elements = editor('2026-03-17T12:00:00Z', {
        'proj-startDate': '2026-03-23', 'proj-eventDate': '2026-03-29', averageTicketPrice: '0',
    });
    elements.averageTicketPrice.input();
    assert.equal(elements['proj-totalTickets'].value, 100);
    elements.averageTicketPrice.value = '50';
    elements.averageTicketPrice.input();
    assert.equal(elements['proj-totalTickets'].value, 170);
});

test('target rate accounts for the launch burst', () => {
    const elements = editor('2026-03-17T12:00:00Z', {
        'proj-startDate': '2026-03-23', 'proj-eventDate': '2026-03-29', initialSalesCount: '12',
        'proj-totalTickets': '147',
    });
    elements['proj-totalTickets'].input.call(elements['proj-totalTickets']);
    assert.equal(elements['proj-dailySalesRate'].value, '5.0');
});
