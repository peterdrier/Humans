import { test, expect, type Page } from '@playwright/test';
import fs from 'node:fs';
import { setTimeout as delay } from 'node:timers/promises';
import { localizedHeading, localizedPages } from './headings';
import { actor, language, manifest, sizes, visit, type Example } from './demo';

// Require an action-specific visible control, heading or fixture value in addition to the MVC result.
// Aliases share the page assertion but get separate navigations, status checks and evidence.
type Signal = { selector?: string; text?: string; value?: string };
const shows = (text: string): Signal => ({ text });
const control = (selector: string, value?: string): Signal => ({ selector, value });
const heading = (text: string): Signal => ({ selector: 'h1,h2,h3', text });
const signals: Record<string, Signal> = {
  'SystemRoles/AddRole': control('select[name=RoleName]'),
  'ProfileEmails/AdminEmails': control('#raw-user-emails'),
  'MemberOutbox/AdminOutbox': shows('Emails the system has sent to this human.'),
  'Google/Human': heading('Google Sync Audit: Dev Volunteer'),
  'UsersAdmin/AdminDetail': shows('dev-volunteer@localhost'),
  'ConsentReviewQueue/Detail': control('form[action$="/Reject"] button[type=submit]'),
  'ProfileView/ViewProfile': heading('Dev Coordinator'),
  'ProfileView/Popover': shows('Dev Test Department'),
  'ProfileView/PublicPopover': shows('Dev Coordinator'),
  'FacilitatedMessage/SendMessage': control('form[action^="/Email/SendMessage/"] button[type=submit]'),
  'Calendar/Team': control('#calendar-timezone'),
  'Calendar/Event': heading('Screen calendar'),
  'Calendar/Edit': control('#Title', 'Screen calendar'),
  'Calendar/EditOccurrence': control('#OverrideStartDateLocal'),
  'CampAdmin/RolesDrillDown': heading('Camp Lead'),
  'CampAdmin/EditRole': control('input[name=Name]', 'Camp Lead'),
  'Camp/Details': heading('Barrio 1'),
  'Camp/SeasonDetails': heading('Barrio 1'),
  'Camp/Contact': control('form[action$="/Contact"] button[type=submit]'),
  'Camp/Edit': control('input[name=Name]', 'Barrio 1'),
  'Camp/Members': shows('Dev Barrio 1 Lead'),
  'Container/Index': control('[data-bs-target="#addContainerModal"]'),
  'CityPlanning/Containers': heading('Barrio 1'),
  'CityPlanning/ContainerMap': control('#container-sidebar'),
  'CityPlanning/PrintContainerPlacements': shows('No containers are placed for this event.'),
  'EventsAdmin/EditVenue': control('#Name', 'Screen tent'),
  'EventsAdmin/EditCategory': control('#Name', 'Screen events'),
  'Events/Edit': control('#Title', 'Screen workshop'),
  'Events/BarrioSubmit': control('#Title', ''),
  'Events/BarrioEdit': control('#Title', 'Screen camp event'),
  'EventsModeration/Edit': control('#Title', 'Screen workshop'),
  'Team/Details': shows('Screen team page'),
  'Team/Join': control('form[action$="/Join"] button[type=submit]'),
  'Team/EditTeam': control('input[name=Name]', 'Dev Test Department'),
  'TeamAdmin/Members': control('#human-search-team-add-member'),
  'TeamAdmin/EditPage': control('#IsPublicPage'),
  'TeamAdmin/EarlyEntry': heading('Early Entry'),
  'TeamResources/Index': heading('Resources'),
  'TeamAdmin/Roles': heading('Screen helper'),
  'TeamAdmin/Roster': shows('Dev Coordinator'),
  'Roles/Owner': heading('Dev Test Department roles'),
  'Roles/Role': shows('Dev Coordinator'),
  'ShiftAdmin/Index': shows('Screen Test Rota'),
  'ShiftAdmin/EmailTeamRotas': heading('Dev Test Department'),
  'ShiftAdmin/EmailRota': heading('Screen Test Rota'),
  'Shifts/SummaryTeam': shows('Dev Test Department'),
  'Shifts/SummaryRota': shows('Screen Test Rota'),
  'Tasks/Team': control('#filter-priority'),
  'Tasks/Details': heading('Screen task'),
  'Guide/Document': control('.guide-content #synthetic-handbook'),
  'Governance/Assembly': shows('Test hall'),
  'Governance/Results': shows('Screen motion'),
  'Google/Resource': heading('screen-helpers@example.invalid'),
  'TeamMessage/SendMessage': control('form[action*="/SendMessage/"] button[type=submit]'),
  'Pleo/Entry': heading('Screen market'),
  'Stripe/Transaction': shows('Screen transaction'),
  'TicketBuy/Order': shows('Screen entry'),
  'TicketsSalesAdmin/Order': shows('dev-shifts-admin@localhost'),
  'TicketsSupportAdmin/Ticket': shows('dev-shifts-admin@localhost'),
  'Governance/Body': shows('Dev Board'),
  'GovernanceAssemblyAdmin/Edit': control('#Location', 'Test hall'),
  'GovernanceVotesAdmin/Edit': control('input[name="Title[en]"]', 'Screen motion'),
  'Cron/Job': heading('development-demo-world'),
  'MailerLiteAdmin/Debug': heading('Audience Debug'),
  'TicketsPlatformAdmin/Index': heading('pretix'),
  'TicketsSalesAdmin/Orders': heading('Ticket orders'),
  'TicketsSupportAdmin/Refunds': heading('Refunds'),
  'TicketsSupportAdmin/Resale': heading('Resale queue'),
  'TicketsSupportAdmin/Cancel': heading('Cancel the event'),
  'TicketsSupportAdmin/Companions': heading('Companion requests'),
  'TicketsSupportAdmin/Report': heading('Sales report'),
  'Workgroups/Details': heading('Screen circle'),
  'Workgroups/Edit': control('input[name=Name]', 'Screen circle'),
  'Workgroups/CreateMeeting': control('#meeting-form input[name=Title]', ''),
  'Workgroups/EditMeeting': control('#meeting-form input[name=Title]', 'Screen meeting'),
  'Workgroups/AddLogEntry': control('form[action$="/Log/Save"] input[name=Title]', ''),
  'Workgroups/EditLogEntry': control('input[name=Title]', 'Screen update'),
  'Workgroups/CreateDocument': control('form[action$="/Documents/Save"] input[name=Title]', ''),
  'Workgroups/Document': shows('Sample document'),
  'Workgroups/EditDocument': control('input[name=Title]', 'Screen draft'),
  'DiditFake/Index': heading('Fake ID check'),
  'SurveyAdmin/Check': control('#wording-check'),
  'SurveyAdmin/CheckResult': shows('Synthetic wording result'),
  'SurveyAdmin/Edit': control('#survey-builder-form input[name="Title[en]"]', 'Screen poll-draft'),
  'SurveyAdmin/Translate': shows('Screen poll-draft'),
  'SurveyAdmin/Preview': shows('Screen introduction'),
  'SurveyAdmin/PreviewPage': shows('Screen question'),
  'SurveyAdmin/PreviewThankYou': shows('Screen thanks'),
  'SurveyAdmin/PreviewEmail': shows('Screen poll-draft'),
  'SurveyAdmin/Send': heading('Screen poll'),
  'SurveyAdmin/Results': control('a[href*="/Export"]'),
  'Survey/Public': shows('Screen introduction'),
  'Survey/PublicPage': shows('Screen question'),
  'Survey/PublicThankYou': shows('Screen thanks'),

  'AdminLegalDocuments/EditLegalDocument': control('input[name=Name]', 'Screen agreement'),
  'Issues/Detail': shows('Where is the synthetic tent?'),
  'GovernanceApplications/Details': shows('help the volunteers welcome new community members'),
  'GovernanceApplications/AdminDetail': shows('help the volunteers welcome new community members'),
  'GovernanceBoardVoting/BoardVotingDetail': shows('help the volunteers welcome new community members'),
  'Campaign/Edit': control('input[name=title]', 'Screen invitation'),
  'Campaign/Detail': heading('Screen invitation'),
  'GrantsAdmin/Program': heading('Screen entitlement'),
  'GrantsAdmin/Edit': control('input[name=Name]', 'Screen entitlement'),
  'StoreAdmin/Edit': control('input[name=Name]', 'Screen bottle'),
  'Store/Order': shows('Barrio 1'),
  'BudgetAdmin/YearDetail': shows('Demo Budget'),
  'BudgetAdmin/CategoryDetail': heading('Demo Build Crew'),
  'Budget/CategoryDetail': heading('Demo Build Crew'),
  'Holded/Entry': shows('Screen supplies'),
  'Holded/Account': shows('Screen supplies'),
  'Finance/CreditorStatement': shows('41000177'),
  'PreapprovalsAdmin/Program': heading('Screen support'),
  'PreapprovalsAdmin/Edit': control('input[name=Name]', 'Screen support'),
  'Preapprovals/Program': heading('Screen support'),
  'Expenses/Detail': shows('Screen invoice'),
  'Expenses/Edit': shows('Screen invoice'),
  'Expenses/NewLine': control('a[href*="type=Invoice"]'),
  'Expenses/Iban': control('input[name=Iban]'),
  'Expenses/LineEdit': control('input[name=Description]', 'Screen invoice'),
  'Expenses/LineProofs': shows('Screen invoice'),

  'AdminAgent/ConversationPrompt': shows('Screen agent question'),
  'Agent/Conversation': shows('Synthetic agent answer'),
  'Agent/ConversationDetail': shows('Synthetic agent answer'),
  'GovernanceVotes/Item': shows('Screen open motion'),
  'GovernanceVotes/Summary': shows('Screen open motion'),
  'GovernanceVotesAdmin/Peek': heading('Live tally'),
  'GovernanceVotes/Details': shows('Screen open motion'),
  'GovernanceVotes/Results': shows('Screen closed motion'),
  'TicketBuy/Resale': control('form:has(input[name=directedToken]) button[type=submit]'),
};

const otherPages: Record<string, Signal> = {
  'TicketsSalesAdmin/Index': shows('Screen counter'),
  'TicketsSalesAdmin/Edit': control('#PlatformKey'),
  'TicketsSalesAdmin/Platforms': control('#platform-screen-counter'),
  'GovernanceApplications/Create': control('form[action$="/Applications/Create"] input[name=ConfirmAccuracy]'),
  'Guide/Index': control('#synthetic-handbook'),
  'Calendar/Index': control('#calendar-timezone'),
  'Calendar/List': control('#calendar-timezone'),
  'CityPlanning/Index': control('#map-page'),
  'CityPlanning/BarrioMap': control('#map-page'),
  'Legal/Index': control('#legal-tabs'),
  'Home/Index': shows('Dev Volunteer'),
  'Profile/UsersMe': heading('Dev Volunteer'),
  'ShiftProfile/ShiftInfo': control('#stepTitle'),
};
const memberPages = new Set([...localizedPages, ...Object.keys(otherPages)]);

async function startSurvey(page: Page, culture: string) {
  await visit(page, '/Survey/screen-poll', 'Survey/Public');
  const start = page.locator('form[action="/Survey/screen-poll/Start"]');
  await start.locator('select[name=Culture]').selectOption(culture);
  await start.locator('button[type=submit]').click();
  await expect(page).toHaveURL(manifest.url + '/Survey/screen-poll/Page');
}

async function verify(page: Page, route: Example, culture: string) {
  const { action, actor: slug, url } = route;
  if (action === 'Survey/PublicPage') await startSurvey(page, culture);
  const response = await visit(page, url, action);
  const headers = response.headers();
  const expectedId = slug === 'anonymous' ? 'anonymous' : manifest.fixture.people[slug];
  expect(headers['x-screen-actor'], slug).toBe(expectedId);
  expect(headers['x-screen-culture'], url).toBe(culture);
  const partial = headers['x-screen-result'] === 'PartialViewResult';
  if (!partial) await expect(page.locator('html')).toHaveAttribute('lang', culture);
  const resource = !route.template && localizedPages.includes(action)
    ? await localizedHeading(page, action, culture)
    : undefined;
  const signal = resource ? heading(resource.expected) : signals[action] ?? otherPages[action];
  expect(signal, action + ' needs a page-specific assertion').toBeDefined();
  const content = page.locator((await page.locator('main').count()) ? 'main' : 'body').first();
  if (signal.selector) {
    let element = page.locator(signal.selector).filter({ visible: true });
    if (signal.text) element = element.filter({ hasText: signal.text });
    await expect(element.first(), url).toBeVisible();
    if (signal.value !== undefined) await expect(element.first()).toHaveValue(signal.value);
  } else {
    await expect(content, url).toContainText(signal.text!, { useInnerText: true });
  }
  const visible = await content.innerText();
  // Ignore IANA time zones such as America/New_York and constant names in setup instructions.
  const keys = [...new Set(visible.match(/(?<![\/\w])[A-Z][a-z][A-Za-z0-9]+_[A-Z][A-Za-z0-9_]{3,}\b/g) ?? [])];
  return { resource, assertion: JSON.stringify(signal), status: response.status(), actual: headers['x-screen-action'], result: headers['x-screen-result'],
    lang: await page.locator('html').getAttribute('lang'), cultureHeader: headers['x-screen-culture'], keys,
    heading: (await content.locator('h1,h2').first().textContent({ timeout: 500 }).catch(() => ''))?.trim() };
}

const routes = manifest.routes.filter(route => !route.file && (route.template || memberPages.has(route.action)));
const samples = new Set(['Camp/Details', 'Team/Join', 'Calendar/Event', 'Survey/PublicPage',
  'Tasks/Details', 'Workgroups/Details', 'Ticket/Attendees', 'Expenses/LineProofs', 'Profile/Me', 'Shifts/Index']);

for (const slug of new Set(routes.map(route => route.actor))) {
  test('Verified screens for ' + slug, async ({ browser }, info) => {
    test.setTimeout(900_000);
    const page = await actor(browser, slug, sizes.desktop);
    const rows: unknown[] = [];
    const failures: string[] = [];
    const examples = routes.filter(route => route.actor === slug);
    const locales = !process.env.SCREEN_ENGLISH_ONLY && examples.some(r => r.audience === 'Public') ? manifest.cultures : ['en'];
    const evidence = info.outputPath(slug + '-screens.json');
    let active = 'en';
    try {
      for (const culture of locales) {
        await page.goto('/Camps', { waitUntil: 'domcontentloaded' });
        await language(page, culture);
        active = culture;
        for (const route of examples) {
          if (route.audience === 'Restricted' && culture !== 'en') continue;
          // Respect the application's 300 requests per user per minute, including secondary requests.
          if (slug === 'anonymous') await delay(1450); // Lower 100/minute IP budget also includes login and telemetry.
          else if (locales.length * examples.length > 200) await delay(285);
          const name = culture + ' ' + route.url;
          await test.step(name, async () => {
            const row = { ...route, culture };
            try {
              const facts = await verify(page, route, culture);
              if (samples.has(route.action) && (culture === 'en' || (culture === 'es' && route.action === 'Team/Join')))
                await page.screenshot({ path: info.outputPath(culture + '-' + route.url.split('/')[1] + '-'
                  + route.action.replace('/', '-') + '.png'), animations: 'disabled' });
              rows.push({ ...row, ...facts, outcome: 'verified' });
            } catch (error) {
              const reason = String(error).split('\n').slice(0, 7).join(' ').slice(0, 480);
              if (failures.length < 3)
                await page.screenshot({ path: info.outputPath('failure-' + failures.length + '.png') }).catch(() => {});
              rows.push({ ...row, outcome: 'blocked', reason });
              failures.push(name + ' ' + reason);
            }
          });
        }
        fs.writeFileSync(evidence, JSON.stringify(rows, null, 2));
      }
    } finally {
      fs.writeFileSync(evidence, JSON.stringify(rows, null, 2));
      if (active !== 'en') {
        await page.goto('/Camps', { waitUntil: 'domcontentloaded' });
        await language(page, 'en');
      }
      await page.context().close();
    }
    expect(failures).toEqual([]);
  });
}
