import { test, expect } from '@playwright/test';
import fs from 'node:fs';
import { actor, manifest, sizes, visit } from './demo';

// Supplemental response checks. These are never counted as localized HTML pages.
const pathFor = (action: string) => manifest.routes.find(r => r.action === action)!.url;
const { people, team, teamId, camp, shiftId } = manifest.fixture;
const department = '/Teams/' + team;
const assembly = pathFor('Governance/Assembly');
const preview = pathFor('GovernanceAssemblyAdmin/Edit').replace(/Edit$/, '');
const motion = pathFor('GovernanceVotesAdmin/Edit').split('/').at(-2)!;
const vote = '/Governance/Votes/' + motion;
const survey = pathFor('SurveyAdmin/Results');
const surveyId = survey.split('/').pop()!;
type Check = {
  slug: string;
  action: string;
  path: string;
  kind: 'lookup' | 'preview' | 'export' | 'redirect' | 'draft' | 'wrong owner';
  target?: string;
  hidden?: string; // fixture text a refused request must not carry
  verify?: (body: string) => void;
};

function matchesVolunteer(body: string) {
  expect(JSON.parse(body)).toEqual(expect.arrayContaining([
    expect.objectContaining({ userId: people.volunteer }),
  ]));
}

const checks: Check[] = [
  { slug: 'coordinator', action: 'TeamAdmin/SearchUsers', kind: 'lookup',
    path: department + '/Members/Search?q=Volunteer', verify: matchesVolunteer },
  { slug: 'coordinator', action: 'TeamAdmin/LookupTicket', kind: 'lookup',
    path: department + '/EarlyEntry/LookupTicket',
    verify: body => expect(JSON.parse(body)).toContainEqual(expect.objectContaining({ userId: people['shifts-admin'] })) },
  { slug: 'teams-admin', action: 'Team/GetTeamGoogleResources', kind: 'lookup',
    path: '/Teams/' + teamId + '/GoogleResources',
    verify: body => expect(JSON.parse(body)).toContainEqual(expect.objectContaining({ type: 'Google Group' })) },
  { slug: 'shifts-admin', action: 'ShiftAdmin/SearchVolunteers', kind: 'lookup',
    path: department + '/Shifts/SearchVolunteers?shiftId=' + shiftId + '&query=Volunteer', verify: matchesVolunteer },
  { slug: 'shifts-admin', action: 'ShiftAdmin/SearchTags', kind: 'lookup',
    path: department + '/Shifts/Tags/Search?q=screen-no-tags', verify: body => expect(JSON.parse(body)).toEqual([]) },
  { slug: 'admin', action: 'TeamAdmin/SearchMembersForRole', kind: 'lookup',
    path: pathFor('TeamAdmin/Roles') + '/SearchMembers?q=Volunteer',
    verify: body => expect(JSON.parse(body)).toContainEqual(expect.objectContaining({ id: people.volunteer })) },
  ...['AnnouncePreview', 'VotingOpenedPreview'].map(name => ({
    slug: 'admin', action: 'GovernanceAssemblyAdmin/' + name, path: preview + name, kind: 'preview' as const,
    // These GETs render to a local JSON response without a delivery step.
    verify: (body: string) => {
      const row = JSON.parse(body);
      expect(row.subject).toMatch(/\S/);
      expect(row.html).toContain('Screen motion');
    },
  })),
  { slug: 'admin', action: 'SurveyAdmin/ExportCsv', kind: 'export', path: survey + '/Export.csv',
    verify: body => { expect(body).toContain('response_id'); expect(body).toContain('Screen question'); } },
  { slug: 'admin', action: 'SurveyAdmin/ExportJson', kind: 'export', path: survey + '/Export.json',
    verify: body => {
      const data = JSON.parse(body);
      expect(data.SurveyId).toBe(surveyId);
      expect(data.Questions).toHaveLength(1);
      expect(data.Rows).toEqual([]);
    } },
  { slug: 'admin', action: 'SurveyAdmin/Official', kind: 'redirect',
    path: '/Survey/Admin/Official/' + surveyId, target: pathFor('Survey/Public') },
  { slug: 'board', action: 'GovernanceVotes/Start', kind: 'redirect',
    path: assembly + '/Vote', target: assembly },
  // A draft is never published. Check that the voting flow cannot expose it as a live ballot.
  { slug: 'board', action: 'GovernanceVotes/Item', kind: 'draft', path: assembly + '/Vote/' + motion, target: assembly },
  { slug: 'board', action: 'GovernanceVotes/Summary', kind: 'draft', path: assembly + '/Vote/Summary', target: assembly },
  { slug: 'volunteer', action: 'GovernanceVotes/Details', kind: 'draft', path: vote },
  { slug: 'volunteer', action: 'GovernanceVotes/Results', kind: 'draft', path: vote + '/Results' },
  { slug: 'admin', action: 'GovernanceVotesAdmin/Peek', kind: 'draft',
    path: '/Governance/Votes/Admin/' + motion + '/Peek' },
  { slug: 'coordinator', action: 'DiditFake/Index', kind: 'wrong owner', path: pathFor('DiditFake/Index') },
  { slug: 'coordinator', action: 'Agent/Conversation', kind: 'wrong owner', path: pathFor('Agent/Conversation'),
    hidden: 'Synthetic agent answer' },
  { slug: 'barrio-1-lead', action: 'Events/BulkUploadTemplate', kind: 'export',
    path: '/Events/Barrio/' + camp + '/BulkUpload/Template',
    verify: body => { expect(body).toContain('Screen events'); expect(body).toContain('DurationMinutes'); } },
];

test('Lookups, previews, exports, redirects and private records return the expected response', async ({ browser }, info) => {
  // The active event uses checkout, so its barcode supersedes those of the imported orders.
  const buyer = await actor(browser, 'shifts-admin', sizes.desktop);
  let barcode: string;
  try {
    await visit(buyer, pathFor('TicketBuy/Order'), 'TicketBuy/Order');
    barcode = await buyer.locator('main .list-group-item code').innerText();
    expect(barcode).toMatch(/\S+/);
  } finally {
    await buyer.context().close();
  }
  const evidence: unknown[] = [];
  for (const slug of new Set(checks.map(c => c.slug))) {
    const page = await actor(browser, slug, sizes.desktop);
    try {
      for (const row of checks.filter(c => c.slug === slug)) {
        await test.step(row.action, async () => {
          let path = row.path;
          if (row.action === 'TeamAdmin/LookupTicket') {
            const previous = await page.evaluate(async url => (await fetch(url)).json(), path + '?q=screen-volunteer');
            expect(previous).toEqual([]);
            path += '?q=' + encodeURIComponent(barcode);
          }
          const [response, body] = await Promise.all([
            page.waitForResponse(r => r.url() === manifest.url + path && r.request().method() === 'GET', { timeout: 5000 }),
            page.evaluate(async path => (await fetch(path)).text(), path),
          ]);
          const headers = response.headers();
          const negative = row.kind === 'draft' || row.kind === 'wrong owner';
          const missing = negative && !row.target;
          // ASP.NET re-executes the error action for a bare NotFound result.
          expect(headers['x-screen-action']).toBe(missing ? 'Home/Error' : row.action);
          expect(headers['x-screen-actor']).toBe(people[slug]);
          if (row.target) {
            expect(response.status()).toBe(302);
            expect(headers.location).toBe(row.target);
          } else if (missing) {
            expect(response.status()).toBe(404);
            expect(body).not.toContain(row.hidden ?? (row.kind === 'draft' ? 'Screen motion' : 'Fake ID check'));
          } else {
            expect(response.status()).toBe(200);
            expect(headers['content-type']).toContain(row.path.endsWith('.csv') || row.action === 'Events/BulkUploadTemplate'
              ? 'text/csv' : 'application/json');
            if (row.kind === 'export') expect(headers['content-disposition']).toContain('attachment;');
            else expect(headers['x-screen-result']).toBe('JsonResult');
            row.verify!(body);
          }
          evidence.push({
            actor: slug, action: row.action, actual: headers['x-screen-action'], url: row.path,
            status: response.status(), kind: row.kind, target: row.target,
            result: headers['x-screen-result'], type: headers['content-type'],
            outcome: negative ? 'negative' : 'verified',
          });
        });
      }
    } finally {
      await page.context().close();
    }
  }
  fs.writeFileSync(info.outputPath('responses.json'), JSON.stringify(evidence, null, 2));
});

// File and image fixtures, apart from the translated pages: the allowed request gets the file, anyone else nothing.
const signatures: Record<string, number[]> = {
  'image/png': [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a],
  'application/pdf': [0x25, 0x50, 0x44, 0x46, 0x2d],
};
const files = manifest.routes.filter(r => r.file);
const fileFor = (action: string) => files.find(r => r.action === action)!.url;
type Refusal = { slug: string; action: string; path: string; answer: 'missing' | 'denied' };
const refusals: Refusal[] = [
  { slug: 'coordinator', action: 'Expenses/Attachment', path: fileFor('Expenses/Attachment'), answer: 'missing' },
  { slug: 'coordinator', action: 'Expenses/AttachmentView', path: fileFor('Expenses/AttachmentView'), answer: 'missing' },
  { slug: 'coordinator', action: 'Issues/Screenshot', path: fileFor('Issues/Screenshot'), answer: 'missing' },
  { slug: 'volunteer', action: 'Pleo/Receipt', path: fileFor('Pleo/Receipt'), answer: 'denied' },
  { slug: 'finance-admin', action: 'Pleo/Receipt', path: fileFor('Pleo/Receipt').replace(/[^/]+$/, 'screen-unknown'),
    answer: 'missing' },
  { slug: 'volunteer', action: 'Store/InvoicePdf', path: fileFor('Store/InvoicePdf'), answer: 'denied' },
  { slug: 'anonymous', action: 'TicketCode/Code', path: '/Tickets/Code/not-a-minted-token', answer: 'missing' },
  // The open vote's tally is embargoed until it closes.
  { slug: 'volunteer', action: 'GovernanceVotes/ResultsCsv', path: pathFor('GovernanceVotes/Details') + '/Results.csv',
    answer: 'missing' },
];

function startsWith(body: Buffer, magic: number[]) {
  return magic.every((byte, i) => body[i] === byte);
}

test('Files and images reach the allowed request only', async ({ browser }, info) => {
  expect(files.map(f => f.action).sort()).toEqual(['Expenses/Attachment', 'Expenses/AttachmentView',
    'GovernanceVotes/ResultsCsv', 'Issues/Screenshot', 'Pleo/Receipt', 'Store/InvoicePdf', 'TicketCode/Code']);
  const evidence: unknown[] = [];
  for (const slug of new Set([...files.map(f => f.actor), ...refusals.map(r => r.slug)])) {
    const page = await actor(browser, slug, sizes.desktop);
    try {
      for (const route of files.filter(f => f.actor === slug)) {
        await test.step(route.action, async () => {
          const response = await page.request.get(route.url, { maxRedirects: 0 });
          const headers = response.headers();
          const body = await response.body();
          const type = headers['content-type'].split(';')[0];
          expect(response.status(), route.url).toBe(200);
          expect(headers['x-screen-action']).toBe(route.action);
          expect(headers['x-screen-result']).toMatch(/^File/);
          if (type === 'text/csv') {
            const header = body.toString('utf8').replace(/^\uFEFF/, '').split('\n')[0].trim();
            expect(header).toBe('Vote,Screen closed motion');
          } else {
            expect(Object.keys(signatures)).toContain(type);
            expect(startsWith(body, signatures[type]), route.url).toBe(true);
          }
          evidence.push({ actor: slug, action: route.action, url: route.url, status: response.status(), type,
            size: body.length, outcome: 'verified' });
        });
      }
      for (const row of refusals.filter(r => r.slug === slug)) {
        await test.step(row.action + ' refused', async () => {
          const response = await page.request.get(row.path, { maxRedirects: 0 });
          const headers = response.headers();
          const body = await response.body();
          if (row.answer === 'denied') {
            expect(response.status(), row.path).toBe(302);
            expect(new URL(headers.location, manifest.url).pathname).toBe('/Account/AccessDenied');
          } else {
            expect(response.status(), row.path).toBe(404);
            // ASP.NET re-executes the error action for a bare NotFound result.
            expect(headers['x-screen-action']).toBe('Home/Error');
          }
          expect(headers['content-type'] ?? '').not.toMatch(/^(image|application\/pdf|text\/csv)/);
          expect(Object.values(signatures).some(magic => startsWith(body, magic))).toBe(false);
          evidence.push({ actor: slug, action: row.action, url: row.path, status: response.status(),
            answer: row.answer, outcome: 'negative' });
        });
      }
    } finally {
      await page.context().close();
    }
  }
  fs.writeFileSync(info.outputPath('files.json'), JSON.stringify(evidence, null, 2));
});
