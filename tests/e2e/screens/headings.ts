import fs from 'node:fs';
import path from 'node:path';
import type { Page } from '@playwright/test';

// Verify translated headings against the repository's own resources. A missing locale key is
// reported separately from a navigation failure, even when the framework falls back to English.
const titles: Record<string, [string, string]> = {
  'About/Index': ['Shared', 'About_Title'],
  'About/Staff': ['Shared', 'About_Staff_Title'],
  'About/Accessibility': ['Shared', 'A11y_Title'],
  'Camp/Index': ['Shared', 'Camp_Plural'],
  'Budget/Summary': ['Budget', 'Budget_OverviewTitle'],
  'Calendar/Agenda': ['Calendar', 'Calendar_Agenda'],
  'Calendar/Create': ['Calendar', 'Calendar_NewEvent'],
  'CantinaProfile/Dietary': ['Cantina', 'Cantina_Dietary_PageTitle'],
  'Consent/Index': ['Consent', 'Consent_Index_Title'],
  'MyData/Index': ['Consent', 'Consent_MyData_Title'],
  'CommunicationPreferences/Index': ['Email', 'Email_CommPrefs_Title'],
  'MemberOutbox/MyOutbox': ['Email', 'Email_Outbox_MyTitle'],
  'Events/Browse': ['Events', 'Events_BrowseTitle'],
  'Events/MySubmissions': ['Events', 'Events_MySubmissionsTitle'],
  'Events/Schedule': ['Events', 'Events_ScheduleTitle'],
  'Events/Submit': ['Events', 'Events_Submission_SubmitTitle'],
  'Expenses/Index': ['Expenses', 'Expenses_MyReportsTitle'],
  'Expenses/New': ['Expenses', 'Expenses_NewExpenseReport'],
  'Expenses/Review': ['Expenses', 'Expenses_ReviewQueue'],
  'Governance/Index': ['Governance', 'Governance_Title'],
  'GovernanceApplications/Index': ['Governance', 'Governance_MyApplications_Title'],
  'GovernanceVotes/Index': ['Governance', 'Governance_Votes_Title'],
  'Home/Privacy': ['Shared', 'Privacy_Title'],
  'Issues/Index': ['Issues', 'Issue_PageTitle'],
  'Issues/New': ['Issues', 'Issue_New_Title'],
  'Notifications/Index': ['Notifications', 'Notifications_PageTitle'],
  'Profile/Me': ['Users', 'Users_Profile_Title'],
  'Profile/Edit': ['Users', 'Users_ProfileEdit_Title'],
  'ProfileEmails/Emails': ['Users', 'Users_Emails_Title'],
  'Profile/Medical': ['Users', 'Users_Profile_DietaryMedical_MedicalConditions_Title'],
  'Rideshare/Index': ['Rideshare', 'Rideshare_Title'],
  'Rideshare/Mine': ['Rideshare', 'Rideshare_MineTitle'],
  'Rideshare/Offer': ['Rideshare', 'Rideshare_OfferTitle_New'],
  'Rideshare/RideRequest': ['Rideshare', 'Rideshare_RequestTitle_New'],
  'Roles/Index': ['Roles', 'Roles_Board_Title'],
  'Search/Index': ['Search', 'Search_GlobalTitle'],
  'Shifts/Index': ['Shifts', 'Shifts_Title'],
  'Shifts/Mine': ['Shifts', 'Shifts_Title'],
  'Store/Index': ['Store', 'Store_Title'],
  'SurveyAdmin/Index': ['Surveys', 'Surveys_Admin_Index_Title'],
  'SurveyAdmin/Create': ['Surveys', 'Surveys_Admin_Builder_TitleNew'],
  'Tasks/Index': ['Tasks', 'Tasks_List_Title'],
  'Tasks/Open': ['Tasks', 'Tasks_Open_Title'],
  'Tasks/Timeline': ['Tasks', 'Tasks_Timeline_Title'],
  'Team/Index': ['Shared', 'Teams_Title'],
  'Team/MyTeams': ['Teams', 'Teams_MyTeams_Title'],
  'Team/Tree': ['Teams', 'Teams_Tree_Title'],
  'TicketBuy/Index': ['Tickets', 'Tickets_Buy_Title'],
  'TicketBuy/Mine': ['Tickets', 'Tickets_Mine_Title'],
  'Users/Birthdays': ['Users', 'Users_Birthdays_Title'],
  'Users/Map': ['Users', 'Users_Map_Title'],
  'Workgroups/Index': ['Workgroups', 'Workgroups_Title'],
  'Workgroups/Apply': ['Workgroups', 'Workgroups_ApplyTitle'],
};

const cached = new Map<string, Record<string, string>>();
export const localizedPages = Object.keys(titles);

async function values(page: Page, section: string, culture: string) {
  const relative = section === 'Shared'
    ? 'Humans.Base/Resources/SharedResource'
    : 'Sections/Humans.' + section + '/' + section + 'Resource';
  const file = path.resolve(__dirname, '../../../src', relative + (culture === 'en' ? '' : '.' + culture) + '.resx');
  let words = cached.get(file);
  if (!words) {
    const xml = fs.readFileSync(file, 'utf8');
    words = await page.evaluate(source => {
      const doc = new DOMParser().parseFromString(source, 'application/xml');
      if (doc.querySelector('parsererror')) throw new Error('Invalid resource XML');
      return Object.fromEntries([...doc.querySelectorAll('data[name]')].map(entry =>
        [entry.getAttribute('name')!, entry.querySelector('value')?.textContent ?? '']));
    }, xml);
    cached.set(file, words);
  }
  return words;
}

export async function localizedHeading(page: Page, action: string, culture: string) {
  const [section, key] = titles[action];
  const local = (await values(page, section, culture))[key];
  const expected = local || (await values(page, section, 'en'))[key];
  if (!expected) throw new Error('Missing resource ' + section + '/' + key);
  return { key, expected, fallback: !local };
}
