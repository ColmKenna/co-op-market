# coop-market

[![CI](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

The coop-market website, its API and its sign-in server. They run on .NET 11, store their data in SQL Server, and start locally with one command through .NET Aspire.

The sign-in server runs **Duende IdentityServer 8** and **ASP.NET Core Identity**. It has:

- sign-in, registration, password reset, two-factor sign-in and external providers;
- an admin console at `/Admin` for clients, APIs, scopes, users, roles, sessions and audit logs.

The website (`CoopMarket.Web`) signs members in and calls the API (`CoopMarket.Api`) for them. Members can set their nearest town or village, lend items, share surplus produce or offer time and skills. Anyone can browse nearby listings by distance and filter by kind. To offer help, choose **Offer time or skills** on the home page and describe what you can do, when you're usually free and where you can help. Photos are optional. **Withdraw offer** removes it from search immediately. You can offer it again from your profile.

A member can ask to borrow an item or collect produce. Its owner says yes or no, and both follow what happens on their activity page. After a yes, the two write to each other and agree terms, or end it. If the terms include money, whoever asked pays it by card before anything changes hands. Once both confirm that an item changed hands, it is on loan until its owner confirms the return. Afterwards, the two can review each other.

Members can also start local **community projects** with a date, area and number of volunteers needed. Once enough volunteers commit, the project is marked fully subscribed and offers a waiting list. Organisers can view committed and waitlisted volunteers or cancel a project, and volunteers can withdraw up to the project date (which reopens the place and alerts the waiting list). After the project date passes, the organiser can close it so everyone who took part can review each other.

> [!IMPORTANT]
> Duende IdentityServer is a commercial product. It is free for development and testing, but production use usually needs a paid license. See [License](#license).

## Contents

- [Prerequisites](#prerequisites)
- [Run it locally](#run-it-locally)
- [Make it yours](#make-it-yours)
- [Connect your own application](#connect-your-own-application)
- [Change the database](#change-the-database)
- [Deploy](#deploy)
- [Test](#test)
- [Settings](#settings)
- [How it is built](#how-it-is-built)
- [Features](#features)
- [License](#license)

---

## Prerequisites

| Tool | Needed for |
|---|---|
| [.NET 11 SDK](https://dotnet.microsoft.com/download), 11.0.100 or later | Everything |
| [Docker](https://www.docker.com/), running | The local SQL Server and mail server, and the integration tests |
| [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) (`pwsh`) | The scripts in `scripts/` |
| Node.js 24.24.0 | Front-end and browser tests |

The commands below are written for PowerShell and run from the repository root.

Trust the local HTTPS certificate once on each machine:

```pwsh
dotnet dev-certs https --trust
```

---

## Run it locally

### 1. Set the passwords

Nothing has a built-in password. Choose your own and store them as user secrets, which stay outside the repository:

```pwsh
dotnet user-secrets set "Parameters:sql-password"            "<SQL Server password>"    --project src/AppHost
dotnet user-secrets set "Parameters:seed-sysadmin-password"  "<administrator password>" --project src/AppHost
dotnet user-secrets set "Parameters:razor-client-secret"     "<any random text>"        --project src/AppHost
dotnet user-secrets set "Parameters:seed-test-user-password" "<test user's password>"   --project src/AppHost
```

For the three passwords, use at least 8 characters with upper-case and lower-case letters, a digit and a symbol. SQL Server rejects weaker ones.

To try payments between members, also store the secret key of a [Stripe sandbox](https://docs.stripe.com/sandboxes), which starts with `sk_test_`. Without it, members can't include money in what they agree:

```pwsh
dotnet user-secrets set "Parameters:stripe-test-secret-key" "<Stripe test secret key>" --project src/AppHost
```

Pay with the card number `4242 4242 4242 4242`, or `4000 0000 0000 0002` to see a card refused. Use any future expiry date and any CVC.

To try payouts too, [turn on Connect](https://docs.stripe.com/connect) for the sandbox. The API opens an Accounts v2 account with an Express dashboard for each member, and the platform covers its fees and losses. Stripe may ask you to agree to that first. A member then sets up payouts under **Account settings**, with [Stripe's test details](https://docs.stripe.com/connect/testing). The API asks Stripe how payments, refunds and payouts stand, so you don't need webhooks.

To try a commission, add `"SharingPayments": { "CommissionPercent": 5 }` to `src/CoopMarket.Api/appsettings.Development.json`.

### 2. Start it

```pwsh
dotnet run --project src/AppHost
```

This starts SQL Server and a mail server in Docker, creates the databases, and starts the sign-in server, the API and the website. The first run takes longer because it downloads the container images. You don't need to install the Aspire CLI.

The console prints a link to the **Aspire dashboard**, which shows the logs and status of each part.

Press Ctrl+C to stop. SQL Server takes about 15 seconds to shut down. Wait for that before you start again, because an early restart can leave the identity server unable to start.

### 3. Open it

| What | Address |
|---|---|
| Website | `https://localhost:7203` |
| Admin console | `https://localhost:7201/Admin` |
| OpenID Connect discovery document | `https://localhost:7201/.well-known/openid-configuration` |
| API: what it contains | `https://localhost:7202/api/v1/info` |
| Mailbox: every email the server sends arrives here, and none are delivered | `http://localhost:8025` |
| Aspire dashboard | `https://localhost:17256` (use the link from the console, which signs you in) |

### 4. Sign in

| Account | User name | Password |
|---|---|---|
| Administrator | `admin@example.com` | Your `seed-sysadmin-password` |
| Test user, with no special rights | `testuser@example.com` | Your `seed-test-user-password` |

These accounts are created only in Development, and only if they don't exist yet. Changing a password in user secrets later doesn't change an existing account.

---

## Make it yours

| To change | Edit |
|---|---|
| The name on pages, in emails and in authenticator apps | `Accounts:ApplicationName` in `src/CoopMarket/appsettings.json` |
| Colours and layout | `shared.css`, `public.css` (sign-in pages) and `admin.css` in `src/CoopMarket/wwwroot/css` |
| The "id" logo | `brand-icon` in `_AuthCardHeader.cshtml` and `_AdminLayout.cshtml`, in `src/CoopMarket/Pages/Shared` |
| Registration, email and external sign-in | [Accounts, email and external sign-in](#accounts-email-and-external-sign-in) |
| The license | `LICENSE`. Choose one for your own code, and keep the MIT notice for the code that came from the template |

---

## Connect your own application

### Register a web application

**In the admin console:** open **Clients**, choose **New client**, and pick the kind of application: web application, single-page app with a backend (BFF), single-page app in the browser, or machine to machine. Any client secret is shown only once.

**For local development**, let the AppHost register it, so that every developer gets it automatically. In `src/AppHost/AppHost.cs`, before `builder.Build()`:

```csharp
var myAppSecret = builder.AddParameter("my-app-secret", true);

identityServer
    .WithEnvironment("Seed__Clients__my-app__DisplayName", "My app")
    .WithEnvironment("Seed__Clients__my-app__Uri", "https://localhost:7300")
    .WithEnvironment("Seed__Clients__my-app__Secret", myAppSecret);
```

Set `Parameters:my-app-secret` in the AppHost's user secrets, then use these values in your application:

| Setting | Value |
|---|---|
| Authority | `https://localhost:7201` |
| Client ID and secret | `my-app`, and the secret you set |
| Flow | Authorization code with PKCE |
| Redirect address | `https://localhost:7300/signin-oidc` |
| Address after signing out | `https://localhost:7300/signout-callback-oidc` |
| Scopes | `openid`, `profile`, `email`, `roles`, `api`, `offline_access` |

A client is added only if its ID isn't in the database yet. After that, change it in the admin console.

If the server refuses a sign-in request, for example because the redirect address is wrong, the browser shows an error page with an error code. In Development it also shows the reason. The server's log has the full details.

### Protect an API

Registering a client this way also creates an API scope called `api`, in an API resource called `api-resource`. To accept those tokens in an API, add the `Microsoft.AspNetCore.Authentication.JwtBearer` package and this:

```csharp
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = "https://localhost:7201";
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidAudiences = ["api-resource"];
    });
```

To use names of your own, create them under **API Resources** and **API Scopes** in the admin console.

### Sign in on a device without a browser

A TV or a command-line tool can let its user sign in on a phone or computer instead:

1. In the admin console, create a client for it. Then choose **Manage flows & URIs** on the client's page, select only the `device_code` grant type, and clear **Require Client Secret**, because a device can't keep a secret.
2. The device sends its client ID and scopes to `/connect/deviceauthorization`. The answer contains a code, the address of the `/device` page, and a link to that page with the code filled in.
3. The device shows the code and the address, or the link as a QR code. The user opens it, signs in, and chooses **Allow** or **Deny**.
4. Meanwhile, the device asks `/connect/token` for its tokens every 5 seconds. The code works for 5 minutes.

---

## Change the database

In Development, the server applies new migrations when it starts. After you change an entity, add a migration. The identity server has three database contexts, so name the one you changed:

```pwsh
dotnet tool restore
dotnet restore
dotnet ef migrations add <Name> --project src/CoopMarket --context ApplicationDbContext --output-dir Migrations/Application
```

| Context | Database | Folder | Holds |
|---|---|---|---|
| `ApplicationDbContext` | `IdentityDb` | `Migrations/Application` | Users, roles, audit log, Data Protection keys, addresses that still get an email about a deleted account |
| `ConfigurationDbContext` | `IdentityConfigDb` | `Migrations/Configuration` | Clients, API resources, scopes |
| `PersistedGrantDbContext` | `IdentityOperationalDb` | `Migrations/Operational` | Authorization codes, refresh tokens, consent, signing keys |

Duende owns the last two, so they usually change only when you upgrade Duende.

The API has one database, `CoopMarketDb`. Each module in `src/CoopMarket.Api/Modules` has its own context, schema and migrations there:

```pwsh
dotnet ef migrations add <Name> --project src/CoopMarket.Api --context MembersDbContext --output-dir Modules/Members/Data/Migrations
```

| Context | Schema | Holds |
|---|---|---|
| `MembersDbContext` | `members` | Member profiles, evidence that waits to be checked, each time an administrator opened it, suspensions and members who are deleting their account |
| `SharingDbContext` | `sharing` | Listings and their photos |
| `ExchangesDbContext` | `exchanges` | Requests for listings, the messages and terms that follow, loans, claims about them, reviews, payments between members and how sharers are paid out |
| `AlertsDbContext` | `alerts` | What members see on their activity page, queued alert emails (without email addresses) and email notification preferences |
| `ModerationDbContext` | `moderation` | What members report, what moderators decide, and each time a moderator opened a private conversation |
| `CatalogueDbContext` | `catalogue` | Seller products and shared category hierarchy |
| `CommerceDbContext` | `commerce` | Marketplace roles, business profiles, change history and salesperson affiliations |
| `OrderingDbContext` | `ordering` | A cart for each member and role, sellers' payment terms, and what they set for one buyer |

A module sends an alert by saving an `OutgoingAlert` in its own schema, together with the change it reports. `AlertSender` delivers it straight away, and a job that runs every minute delivers any that were left. Other such jobs close requests that nobody answered in time, remind borrowers and report overdue loans, make listings follow their exchanges if that was interrupted, remove listings that a moderator decided on, delete old reports, delete claims 6 years after they closed, delete evidence that nobody checked within 30 days, and delete the data and account of members who asked for it.

The website keeps one table there too, in `SessionsDbContext` (schema `website`, in `src/CoopMarket.Web/Sessions/Data`). It lists the sessions that have ended, so that a copied cookie stops working.

`RefusalsDbContext` (schema `security`, in `src/CoopMarket.Modules/Refusals`) records each request that the API or the website refused to someone signed in. The database rejects changes and deletions there, in `moderation.ConversationAccesses`, in `members.EvidenceViews` and in the sign-in server's `AuditLogEntries`. The last one makes one exception: when someone deletes their account, their name is replaced with "Deleted account". To change this context, name both projects:

```pwsh
dotnet ef migrations add <Name> --project src/CoopMarket.Modules --startup-project src/CoopMarket.Api --context RefusalsDbContext --output-dir Refusals/Migrations
```

> [!NOTE]
> **The database has to be SQL Server.** The registrations, the migrations and the local container are all specific to it. To use another database, you would change all three registrations and recreate every migration. Decide this before you build on the project.

---

## Deploy

Outside Development, the server doesn't create databases, accounts or clients, and it won't start until the required settings are in place. Follow these steps in order for a new environment.

### 1. Publish

```pwsh
dotnet publish src/CoopMarket -c Release -o artifacts/publish
```

### 2. Provide the settings

Use environment variables or your platform's secret store. **User secrets are not read outside Development.** In an environment variable, write `__` in place of `:`, as in `IdentityServer__IssuerUri`.

| Setting | Value |
|---|---|
| `ConnectionStrings:IdentityDb`<br>`ConnectionStrings:IdentityConfigDb`<br>`ConnectionStrings:IdentityOperationalDb` | One connection string for each database |
| `AllowedHosts` | Your public host name, such as `auth.example.com`. `*` is refused |
| `IdentityServer:IssuerUri` | Your public address, such as `https://auth.example.com` |
| `IdentityServer:SigningCertificatePath`<br>`IdentityServer:SigningCertificatePassword` | A `.pfx` certificate that signs tokens |
| `DataProtection:CertificatePath`<br>`DataProtection:CertificatePassword` | A second `.pfx` certificate, which encrypts stored keys |

The API needs three more, and doesn't start without them:

| Setting | Value |
|---|---|
| `Verification:EvidenceKey` | A random secret of at least 32 characters. It encrypts the photos that members send to be verified, and those they add to claims. Keep it out of the database and its backups. If you change it, evidence that is still waiting can't be read, and members have to send it again. Photos in claims are then lost |
| `Suspension:ContactEmail` | The email address where a suspended member, or a member of a decided claim, can object, and where members can ask what the copy of their data leaves out |
| `AccountDeletion:ClientSecret` | The secret of the client that lets the API delete accounts. You create it in [step 5](#5-start-the-server-and-finish-the-setup) of the setup |

Database backups can still hold evidence that the site has deleted, so don't keep them longer than you need. The AppHost makes a key for local use.

Other settings are optional. See [Settings](#settings).

### 3. Create the databases

Build one migration program for each database, then run them against your server:

```pwsh
pwsh -File ./scripts/Create-MigrationBundles.ps1

./artifacts/migrations/identity      --connection "<IdentityDb connection string>"
./artifacts/migrations/configuration --connection "<IdentityConfigDb connection string>"
./artifacts/migrations/operational   --connection "<IdentityOperationalDb connection string>"
```

For the API and the website, also run `./artifacts/migrations/members`, `./artifacts/migrations/sharing`, `./artifacts/migrations/exchanges`, `./artifacts/migrations/alerts`, `./artifacts/migrations/moderation`, `./artifacts/migrations/commerce`, `./artifacts/migrations/catalogue`, `./artifacts/migrations/ordering`, `./artifacts/migrations/security` and `./artifacts/migrations/website` with the `CoopMarketDb` connection string. The website needs that connection string too.

- They run on the kind of system that built them. To build them for another kind, name it, for example `-RuntimeIdentifier linux-x64`.
- For Windows, their names end in `.exe`.
- The machine that runs them needs the .NET 11 runtime.
- Running them again is safe. Do so for each release, before you start the new version.

### 4. Create the first administrator

Run the published server once with `--bootstrap-admin`. It needs all the settings from step 2, plus these two:

```pwsh
$env:AdminBootstrap__Email    = "admin@your-company.example"
$env:AdminBootstrap__Password = "<a strong password>"

cd artifacts/publish
dotnet CoopMarket.dll --bootstrap-admin
```

The log says `Administrator account '…' successfully created`, and the program exits. Remove both settings afterwards.

If the account already exists, the command changes nothing. It can't be used to restore an administrator who was demoted.

### 5. Start the server and finish the setup

Start the server the usual way for your platform, sign in at `/Admin`, then:

1. Under **Identity Resources**, create `profile`, `email` and any others your applications ask for. `openid`, which every application needs, is already there.
2. Under **API Scopes** and **API Resources**, create the ones your APIs need.
3. Under **Clients**, register your applications. The website (`CoopMarket.Web`) needs these settings to keep its sessions in step with the server:
   - back-channel logout address: `https://<website>/signout-backchannel`, with **Back-channel Logout Session Required** off and no front-channel address;
   - refresh token expiration: sliding, 2592000 seconds (30 days), and an absolute limit of 31536000 (a year).

4. Under **Roles**, create `Moderator`, and give it to the people who handle what members report. They find the reports from their activity page on the website. Administrators can handle them too.

5. Let the API delete accounts, and add account details to the copy of their data that members can download. Create the API scopes `accounts.delete` and `accounts.read`, and a machine-to-machine client that may use only those two. Its tokens can delete any account except those of administrators and moderators, and read any account's name and email address, so keep the client's secret in the API's secret store, as `AccountDeletion:ClientSecret`. If its client ID isn't `coopmarket-api`, set `AccountDeletion:ClientId` too.

To stop a member from taking part, suspend them on the website: open **Members to review** from your activity page, or the member's profile. That hides their listings, closes what hasn't changed hands and tells the people affected, while anything on loan can still be returned. **Suspend User** in the admin console is different. It only stops the account from signing in, so a borrower couldn't arrange a return. Use it for a stolen account.

### Behind a proxy or load balancer

If HTTPS ends at a proxy, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` and have the proxy send `X-Forwarded-Proto` and `X-Forwarded-For`. Otherwise the server publishes `http://` addresses, and applications can't sign in. This setting trusts those headers from any sender, so make sure the server can be reached only through the proxy.

### Health checks

`/health` and `/alive` exist only in Development. Elsewhere, check that `/.well-known/openid-configuration` returns 200. Send your public host name in the `Host` header, because other names are refused.

### Before you go live

- [ ] Run one instance. The caches and the email queue are kept in memory, so changes made on one instance would reach the others late.
- [ ] Set your Duende license key as `options.LicenseKey` in `AddIdentityServer` in `Program.cs`. Read it from configuration rather than writing it in the code.
- [ ] Set up [email](#accounts-email-and-external-sign-in) if people should be able to reset a forgotten password.
- [ ] If registration is on, limit requests per visitor to `/Account/Login`, `/Account/Register`, `/Account/ResendConfirmation` and `/Account/ForgotPassword` at your proxy. The server limits only the number of emails to each address.
- [ ] If an application's back-channel logout address is on a private network, add its host to `IdentityServer:BackChannelLogout:AllowedHosts`.

---

## Test

```pwsh
# Everything
dotnet test CoopMarket.slnx

# Unit tests only: fast, and no Docker needed
dotnet test tests/unit/CoopMarket.Admin.UnitTests

# Integration tests: the whole server, some of them on SQL Server in Docker
dotnet test tests/integration/CoopMarket.Admin.IntegrationTests
```

Without Docker running, the SQL Server tests fail rather than being skipped.

**Admin console scripts and components:**

```pwsh
cd src/CoopMarket
npm ci
npm run test:admin-ui
```

The console uses two components in `wwwroot/lib` that contain local accessibility fixes. If you upgrade one, keep the changes listed at the top of its file and run these tests.

**Website and API:**

```pwsh
dotnet test tests/unit/CoopMarket.Api.UnitTests
dotnet test tests/integration/CoopMarket.Platform.IntegrationTests
```

**Browser tests** run against the started application. See [tests/e2e](tests/e2e/README.md).

CI runs all of these on each pull request, and also checks colour contrast. If a browser test fails, the run's **browser-tests** download contains a recording to open with `npx playwright show-trace`.

---

## Settings

The identity server reads these from `src/CoopMarket/appsettings.json`, environment variables, and user secrets in Development. [Deploy](#deploy) lists the ones you must set outside Development.

### Accounts, email and external sign-in

```json
{
  "Accounts": {
    "ApplicationName": "Contoso",
    "AllowRegistration": true
  },
  "Email": {
    "Host": "smtp.example.com",
    "Port": 587,
    "Security": "StartTls",
    "Username": "<user name>",
    "Password": "<password>",
    "FromAddress": "accounts@example.com"
  },
  "ExternalProviders": {
    "contoso": {
      "DisplayName": "Contoso",
      "Authority": "https://login.contoso.example",
      "ClientId": "<client id>",
      "ClientSecret": "<client secret>"
    }
  }
}
```

- **`Accounts:AllowRegistration`** is off by default and needs an email server. The server won't start with registration on and no `Email:Host`. The AppHost turns it on locally and sends email to the local mailbox. Give `CoopMarket.Web` the same setting, which shows its **Create an account** button.
- **The privacy notice is a draft.** Outside Development, the server won't start with registration on until you finish the text in `Pages/Shared/_PrivacyNotice.cshtml` and remove `-draft` from `PrivacyNotice.Version`. Change the version whenever the text changes, because it is saved with each person's consent.
- **`Email:Security`** is `StartTls`, `Tls` or `None`. `None` is refused when there is a user name, because the password would be sent unencrypted.
- **Emails wait in memory** and are tried three times. Any still waiting when the server stops are lost, and the user has to ask for another.
- **External providers** can be any OpenID Connect provider. Give each one the redirect address `https://<your-host>/signin-<name>`, for example `https://auth.example.com/signin-contoso`.
- **External accounts are never linked by matching email address.** The user signs in first and links the account from `/Account/Manage`. Signing in through a provider never creates an account, because only the registration form collects the consents.

Keep passwords and client secrets in user secrets or your secret store, not in `appsettings.json`.

### Other settings

| Setting | Default | Purpose |
|---|---|---|
| `AdminConsole:DefaultPageSize` | 10 | Rows on each page of the admin lists |
| `IdentityServer:Caching:ClientStoreExpirationSeconds`<br>`…:ResourceStoreExpirationSeconds`<br>`…:CorsExpirationSeconds` | 900 | How long client, scope and CORS lookups are cached. Changes made in the console apply at once; changes made directly in the database wait for this |
| `IdentityServer:Caching:SecurityStampExpirationSeconds` | 60 | The same, for the check that ends a user's sessions |
| `IdentityServer:BackChannelLogout:TimeoutSeconds` | 10 | Time allowed for each sign-out notification, from 1 to 60 |
| `IdentityServer:BackChannelLogout:MaxConcurrency` | 8 | Sign-out notifications sent at once, from 1 to 32 |
| `IdentityServer:BackChannelLogout:AllowedHosts` | none | Private or local hosts that may receive sign-out notifications |
| `IdentityServer:TokenLifetimes:*` | 3600, 300, 300 | Access token, identity token and authorization code lifetimes in seconds, for clients the server adds in Development. Set other clients' lifetimes in the console |
| `Moderation:HistoryYears` | 6 | For the API: how long a closed report is kept, from 1 to 100 |
| `AccountDeletion:ClientId` | `coopmarket-api` | For the API: the client that the sign-in server lets delete accounts |
| `SharingPayments:StripeSecretKey` | none | For the API: lets members include money in what they agree. Only Stripe test keys (`sk_test_…`) work, until the site is ready to take real money. Any other key leaves payments, payouts and refunds off |
| `SharingPayments:CommissionPercent` | 0 | For the API: how many percent the platform keeps of the money that members pay each other, from 0 to 50, such as 2.5. A change counts for amounts that members propose from then on. A refund gives the same part of the commission back |
| `Suspension:HistoryYears` | 6 | For the API: how long a suspension is kept after it ended, from 1 to 100 |
| `Seed:*` | | Accounts and clients to add. Development only, and usually set by the AppHost |

The AppHost also reads `SqlServer:Port`, which gives the local SQL Server a fixed port so that you can connect other tools to it.

---

## How it is built

```text
+----------------+   sign-in   +--------------------+
| CoopMarket.Web | ----------> |     CoopMarket     |
| (Razor Pages)  |    OIDC     | (Duende IS8 +      |
+-------+--------+             |  ASP.NET Identity) |
        |                      +---------+----------+
        | access token                   ^
        v                                |
+-----------------+    token checks      |
| CoopMarket.Api  | ---------------------+
|    Members      |
+-------+---------+
        |
        v
  [ CoopMarketDb ]

.NET Aspire (AppHost) starts all three.
```

| Path | Contents |
|---|---|
| `src/CoopMarket` | The server: IdentityServer, the account pages and the admin console |
| `src/CoopMarket.Admin.Services` | The rules behind the admin console: validation, changes and audit. It doesn't reference the server's database context or user type; the server supplies adapters |
| `src/AppHost` | Starts everything locally with .NET Aspire |
| `src/ServiceDefaults` | Shared telemetry, health checks and security headers |
| `src/CoopMarket.Api` | The API. Each business area is a [module](#add-a-module-to-the-api) with its own folder |
| `src/CoopMarket.Web` | The website, in Razor Pages. It keeps the access tokens, so the browser never sees them, and ends its sessions when the server says so |
| `src/CoopMarket.Modules` | Database setup and the record of refused requests, shared by the API and the website |
| `src/Shared` | The website's sign-in setup |
| `tests/unit` | Tests that need no web server or database server |
| `tests/integration` | Tests that start the server or use SQL Server |
| `tests/e2e` | Browser tests |
| `scripts` | Migration programs and checks |

Package versions are set in `Directory.Packages.props`, and the SDK version in `global.json`.

### Add a module to the API

Each module is a folder in `src/CoopMarket.Api/Modules`. `Members` is the one to copy:

- `MembersModule.cs` registers the module's services. `Program.cs` calls it, and lists the module in `/api/v1/info`.
- `Data` holds the module's database context and migrations.

A module never reads another module's tables. It uses a public interface that the other module offers, or an event.

A new module also needs a line in `scripts/Create-MigrationBundles.ps1`.

Every page and endpoint needs sign-in unless you mark it `[AllowAnonymous]`. To refuse someone, use an authorization policy or `Forbid()`, and the refusal is recorded for you. If you answer "not found" instead, to hide something, call `RefusalLog.RecordAsync` first.

A module asks another for something only through an interface, such as `IMemberDirectory`.

People choose their area from `src/CoopMarket.Api/Places/places.txt`. Its names and positions are based on [GeoNames](https://www.geonames.org/) and used under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), so keep the credit on the pages that show the list.

---

## Features

### Account pages

- **Registration** (`/Account/Register`): a new user gives their name, confirms that they are 18 or older and agrees to the privacy notice. The page answers the same way whether or not the address already has an account.
- **Email confirmation**: a new user must open the link sent to them and press a button before they can sign in. The link works for 24 hours. Asking for another (`/Account/ResendConfirmation`) stops the earlier ones working.
- **Sign-in** (`/Account/Login`): five wrong passwords or two-factor codes in a row pause sign-in for 15 minutes, and the owner gets an email. The page shows one message for every failure, so it doesn't reveal which addresses have an account.
- **Remember me**: a session ends when the browser closes, or after 30 days without a visit if the box is ticked. It has no effect for administrators, or after signing in with a recovery code.
- **Forgotten password** (`/Account/ForgotPassword`): a reset link works once, for up to 1 hour. Using it ends a pause and every session of theirs, on the website too.
- **Two-factor sign-in** (`/Account/Manage`): any authenticator app, plus 10 single-use recovery codes. An administrator can turn it off for someone who has lost both, from **Users → Details**.
- **Consent** (`/consent`): users choose what an application may use. To ask them, open the client, choose **Configure token lifetimes**, and select **Require Consent**. The **Required** and **Emphasize** settings of each scope apply here.
- **Device sign-in** (`/device`): a user approves a TV or command-line tool by entering the code it shows. See [Sign in on a device without a browser](#sign-in-on-a-device-without-a-browser).

### Admin console

Only users in the `SysAdmin` role can open `/Admin`.

| Section | What you can do |
|---|---|
| **Clients** | Create, copy and edit applications: addresses, scopes, token lifetimes and secrets |
| **API Resources**, **API Scopes** | Define your APIs and the access that applications can ask for |
| **Identity Resources** | Define which user details applications can ask for. `openid` is protected |
| **Users**, **Roles** | Create users, reset passwords, assign roles and claims |
| **Persisted Grants** | Find and revoke refresh tokens, codes and consent |
| **Audit Log** | See who changed what, including failed attempts, and who was refused a console page |
| **Diagnostics**, **Signing Keys** | Check the databases, signing keys and settings |

### Security

- **Closed by default.** A new page needs a signed-in user unless it says otherwise.
- **Changes apply at once.** When you reset a password or remove a role, the user's existing sessions end on their next request.
- **The last administrator is protected.** The console won't delete or demote them. A deleted or demoted administrator isn't recreated at startup outside Development.
- **No silent fallbacks.** Outside Development, the server won't start without its certificates, host name and issuer address, or with database migrations missing.
- **Sign-out reaches every application** that registered a front-channel or back-channel logout address. Back-channel notifications can't be sent to private addresses unless you allow them.
- **Expired tokens are deleted** every hour.

---

## License

The code in this repository is under the [MIT License](LICENSE).

**Duende IdentityServer is not covered by it.** It is a commercial product with its own license. It is free for development and testing, and for qualifying companies and open-source projects. Other production use needs a paid license. Read the [Duende licensing terms](https://duendesoftware.com/products/identityserver) before you deploy.
