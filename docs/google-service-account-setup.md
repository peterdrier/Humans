# Google & External Service Setup

This guide covers creating the Google and GitHub credentials the application needs. Production and QA/dev should use **separate Google Cloud projects** so credential rotation and quota limits don't affect each other.

**Replacing a key on a running deployment? Use `/Debug/Configuration`** (Board or Admin). It lists, for every credential the app reads (these and Pleo, Holded, Stripe, MailerLite and the rest), where to make it, every scope or permission the code needs, the exact environment variable and how to check it. That text lives beside the code that makes the calls (`GoogleCredentials.cs`, `GoogleMapsCredentials.cs`, `HostCredentials.cs`) and wins where this guide disagrees.

## Overview

| Credential | Config Key | Type | Purpose |
|------------|-----------|------|---------|
| Google OAuth Client | `Authentication:Google:ClientId/ClientSecret` | OAuth 2.0 Client ID | "Sign in with Google" for users |
| Google Workspace Service Account | `GoogleWorkspace:ServiceAccountKeyPath` or `ServiceAccountKeyJson` | Service Account Key | Drive, Groups, Drive Activity APIs |
| Google Maps API Key | `GoogleMaps:ApiKey` | API Key | Volunteer location map, address autocomplete |
| GitHub Access Token | `GitHub:AccessToken` | Personal Access Token | Legal document sync from GitHub repo |

---

## Step 1: Create Google Cloud Projects

Create **two** projects in [Google Cloud Console](https://console.cloud.google.com/):

| Project | Suggested Name | Purpose |
|---------|---------------|---------|
| Production | `humans-prod` | Live site (`humans.nobodies.team`) |
| QA/Dev | `humans-dev` | Local dev + staging (`humans.n.burn.camp`) |

All Google credentials below are created per-project, giving each environment its own keys, quotas, and audit trail.

---

## Step 2: Google OAuth Client (User Login)

Users sign in with "Sign in with Google". This requires an OAuth 2.0 Client ID in each project.

### 2a. Configure the OAuth Consent Screen

1. Go to **APIs & Services** > **OAuth consent screen**
2. Choose **External** user type (allows any Google account, not just your domain)
3. Fill in:
   - **App name**: `Humans` (or `Humans Dev` for the dev project)
   - **User support email**: `admin@nobodies.team`
   - **Authorized domains**: `nobodies.team`, `burn.camp`
   - **Developer contact email**: `admin@nobodies.team`
4. **Scopes**: Add `email` and `profile` (these are non-sensitive, no verification needed)
5. **Test users**: Not needed since the app doesn't request sensitive scopes
6. Click **Publish App** to move out of testing mode (otherwise only test users can log in)

### 2b. Create the OAuth Client ID

1. Go to **APIs & Services** > **Credentials** > **Create Credentials** > **OAuth client ID**
2. Application type: **Web application**
3. Name: `Humans Web` (or `Humans Web Dev`)
4. **Authorized JavaScript origins**:
   - Production: `https://humans.nobodies.team`
   - QA/Dev: `https://humans.n.burn.camp`, `https://localhost:5001`, `http://localhost:5000`
5. **Authorized redirect URIs**:
   - Production: `https://humans.nobodies.team/signin-google`
   - QA/Dev: `https://humans.n.burn.camp/signin-google`, `https://localhost:5001/signin-google`
6. Copy the **Client ID** and **Client Secret**

### 2c. Configure in the App

Local development (user secrets):
```bash
dotnet user-secrets set "Authentication:Google:ClientId" "your-client-id.apps.googleusercontent.com"
dotnet user-secrets set "Authentication:Google:ClientSecret" "GOCSPX-your-secret"
```

Docker / production (environment variables):
```
Authentication__Google__ClientId=your-client-id.apps.googleusercontent.com
Authentication__Google__ClientSecret=GOCSPX-your-secret
```

---

## Step 3: Google Workspace Service Account

The service account manages Drive folders, Google Groups, and monitors Drive Activity. It authenticates as itself (no domain-wide delegation or impersonation).

### 3a. Enable APIs

Go to **APIs & Services** > **Library** and enable:

| API | Purpose |
|-----|---------|
| **Google Drive API** | Create folders, manage sharing permissions |
| **Admin SDK API** | Group membership, and listing and managing user accounts |
| **Google Drive Activity API** | Monitor permission changes on shared resources |
| **Cloud Identity API** | Create and look up Google Groups; the health check |
| **Groups Settings API** | Read and correct each group's settings |
| **Cloud Translation API** | Translate survey and assembly-vote text (needs billing on the project) |

### 3b. Create the Service Account

1. Go to **IAM & Admin** > **Service Accounts** > **Create Service Account**
2. Name: `humans-sync` (or `humans-sync-dev`)
3. Skip the optional "Grant access" steps
4. Click **Done**
5. Open the new service account > **Keys** tab > **Add Key** > **Create new key** > **JSON**
6. Save the downloaded JSON file securely — this is the only copy

The service account email will look like: `humans-sync@humans-prod.iam.gserviceaccount.com`

### 3c. Assign Admin Roles

The service account needs admin roles to manage Google Groups and list user accounts:

1. Go to [Google Workspace Admin Console](https://admin.google.com/) (not Cloud Console)
2. **Account** > **Admin roles**

**Groups Admin** (required for group management):
3. Select **Groups Admin** > **Assign service accounts**
4. Enter the service account email from step 3b

**User Management Admin** (required for listing @nobodies.team accounts):
5. Select **User Management Admin** > **Assign service accounts**
6. Enter the same service account email

Both roles grant Admin SDK access without domain-wide delegation or impersonation.

### 3d. Share Resources with the Service Account

Since the service account doesn't use impersonation, it can only access resources explicitly shared with it:

- **Shared Drives**: add the service account email as **Manager**. Lower roles cannot restrict inherited access on a folder, which the sync does.
- **Google Groups**: nothing per group; the Groups Admin role covers them.

### 3e. Configure in the App

Local development (user secrets):
```bash
dotnet user-secrets set "GoogleWorkspace:ServiceAccountKeyPath" "/path/to/service-account-key.json"
```

Docker / production (environment variable with JSON content):
```
GoogleWorkspace__ServiceAccountKeyJson={"type":"service_account","project_id":"...","private_key":"..."}
```

Use `ServiceAccountKeyPath` for file-based credentials, or `ServiceAccountKeyJson` for inline JSON (useful in container environments where mounting files is inconvenient).

### Service Account OAuth Scopes (Automatic)

The app requests these scopes automatically — no manual configuration needed:

| Scope | Used By | Purpose |
|-------|---------|---------|
| `https://www.googleapis.com/auth/drive` | Drive permissions client | Read and change sharing, create folders, restrict inherited access |
| `https://www.googleapis.com/auth/drive.readonly` | Team resource client | Validate a Drive link |
| `https://www.googleapis.com/auth/drive.activity.readonly` | Drive activity client | Monitor permission changes |
| `https://www.googleapis.com/auth/admin.directory.group.readonly` | Directory client | List the domain's groups |
| `https://www.googleapis.com/auth/admin.directory.group.member` | Group membership client | List, add and remove group members |
| `https://www.googleapis.com/auth/admin.directory.user` | Workspace user client | List, create, suspend and reactivate accounts; reset passwords |
| `https://www.googleapis.com/auth/admin.directory.user.readonly` | Drive activity client | Resolve a person to an email |
| `https://www.googleapis.com/auth/admin.directory.user.security` | Workspace user client | Backup verification codes |
| `https://www.googleapis.com/auth/cloud-identity.groups` | Group provisioning client | Create and look up groups |
| `https://www.googleapis.com/auth/cloud-identity.groups.readonly` | Team resource client, health check | Link an existing group; the health probe |
| `https://www.googleapis.com/auth/apps.groups.settings` | Group provisioning client | Read and correct group settings |
| `https://www.googleapis.com/auth/cloud-translation` | Translation client | Translate text |

Which call needs which API, role or sharing rule is kept beside the clients, in `src/Sections/Humans.Google/GoogleCredentials.cs`, and shown at `/Debug/Configuration`.

---

## Step 4: Google Maps API Key

Used for the volunteer location map and address autocomplete on the profile edit page.

### 4a. Create the API Key

1. Go to **APIs & Services** > **Library** and enable **Maps JavaScript API** and **Places API (New)** (the profile's city search uses the new autocomplete, not the older "Places API")
2. Go to **Credentials** > **Create Credentials** > **API key**
3. Click **Edit** on the new key to add restrictions:

### 4b. Restrict the Key

**Application restriction** — HTTP referrers:
- Production: `https://humans.nobodies.team`
- QA and PR previews: `https://*.n.burn.camp`
- Local development: `http://localhost:*`

**API restriction** — restrict to:
- Maps JavaScript API
- Places API (New)

### 4c. Configure in the App

Local development (user secrets):
```bash
dotnet user-secrets set "GoogleMaps:ApiKey" "AIza..."
```

Docker / production (environment variable):
```
GoogleMaps__ApiKey=AIza...
```

---

## Step 5: GitHub Access Token

Used to sync legal documents, statutes and ticket rules from the `nobodies-collective/legal` repository, to show linked pull requests on Governance agendas, and as the fallback token for the Guide and the assistant's Community FAQ.

### 5a. Create a Fine-Grained Personal Access Token

1. Go to [GitHub Settings > Developer settings > Personal access tokens > Fine-grained tokens](https://github.com/settings/tokens?type=beta)
2. **Token name**: `humans-legal-sync` (or `humans-legal-sync-dev`)
3. **Resource owner**: `nobodies-collective`. **Repository access**: **Only select repositories** > `legal`, plus `knowledge-base` (private; the Community FAQ) and any private repository Governance agendas link pull requests from
4. **Permissions**: Repository permissions > **Contents**: Read-only and **Pull requests**: Read-only
5. **Expiration**: Set a reminder to rotate before expiry

### 5b. Configure in the App

Local development (user secrets):
```bash
dotnet user-secrets set "GitHub:AccessToken" "github_pat_..."
```

Docker / production (environment variable):
```
GitHub__AccessToken=github_pat_...
```

---

## Full Configuration Reference

### appsettings.json (checked into source — no secrets)

```json
{
  "Authentication": {
    "Google": {
      "ClientId": "",
      "ClientSecret": ""
    }
  },
  "GoogleWorkspace": {
    "ServiceAccountKeyPath": "",
    "ServiceAccountKeyJson": "",
    "Domain": "nobodies.team",
    "UseSharedDrives": false,
    "Groups": {
      "WhoCanViewMembership": "ALL_MEMBERS_CAN_VIEW",
      "WhoCanPostMessage": "ANYONE_CAN_POST",
      "AllowExternalMembers": true
    }
  },
  "GoogleMaps": {
    "ApiKey": ""
  },
  "GitHub": {
    "Owner": "nobodies-collective",
    "Repository": "legal",
    "Branch": "main",
    "AccessToken": ""
  }
}
```

### Environment Variables (docker-compose / Coolify)

```bash
# Google OAuth (user login)
Authentication__Google__ClientId=...
Authentication__Google__ClientSecret=...

# Google Workspace (service account — use one or the other)
GoogleWorkspace__ServiceAccountKeyPath=/path/to/key.json
GoogleWorkspace__ServiceAccountKeyJson={"type":"service_account",...}

# Google Maps
GoogleMaps__ApiKey=AIza...

# GitHub
GitHub__AccessToken=github_pat_...

# Database
POSTGRES_PASSWORD=...
```

### .env.example

The `.env.example` at the repo root has the Docker Compose variables. Copy to `.env` and fill in.

---

## Dev vs Production Checklist

| Item | Dev/QA | Production |
|------|--------|------------|
| Google Cloud project | `humans-dev` | `humans-prod` |
| OAuth redirect URIs | `localhost`, `humans.n.burn.camp` | `humans.nobodies.team` |
| OAuth consent screen | Can stay in "Testing" mode | Must be **Published** |
| Maps API key referrer restriction | `localhost:*`, `humans.n.burn.camp/*` | `humans.nobodies.team/*` |
| Service account | `humans-sync@humans-dev.iam.gserviceaccount.com` | `humans-sync@humans-prod.iam.gserviceaccount.com` |
| Service account Groups Admin role | Assign in Workspace Admin | Assign in Workspace Admin |
| Service account User Management Admin role | Assign in Workspace Admin | Assign in Workspace Admin |
| Shared Drive folders | Share with dev service account | Share with prod service account |
| Google Groups | Add dev service account as Manager | Add prod service account as Manager |
| GitHub token | Can share with dev | Separate token recommended |

---

## Verifying the Setup

After configuring credentials, check the **Admin > Configuration** page (`/Debug/Configuration`). It shows which keys are set and which are missing. The `google-workspace` entry of `/health` (not `/health/ready`) verifies Google Workspace connectivity.
