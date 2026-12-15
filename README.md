# ClinicBooking

ClinicBooking is a **local clinic booking and operations prototype** built with ASP.NET Core Razor Pages, EF Core, SQLite, ASP.NET Core Identity, MailKit, and Bootstrap 5. It models day-to-day clinic scheduling and patient experience across **Admin**, **Staff**, **Doctor**, and **Patient** roles — including `Asia/Manila` time zone handling, doctor profiles and searchable directory, post-visit ratings and moderation, per-service booking rules, group sessions, link-based telehealth visits, offline session packages, per-role notification preferences, doctor schedules and breaks, leave and clinic holidays, service-based slot booking, staff day/week calendars, check-in and live waiting queues, family dependents, waitlists, `.ics` calendar exports, automated 24-hour reminders, and Admin analytics reports.

*Built with AI assistance as a full-stack ASP.NET Core portfolio project.*

> **Local Prototype & Privacy Notice:** This project is a **local prototype**, not a production clinical system. It does **not** include payments, medical records, prescriptions, cloud hosting, or SMS messaging. **Use fake data only — never enter or store real patient data (PHI/PII).**

## Features

- **Clinic Time Zone & Safe Database Handling:** `ClinicClock` (backed by `TimeProvider`, configurable via `Clinic:TimeZoneId`, default `Asia/Manila`) governs all business rules, calendars, queue resets, reports, seeding, and validation. Appointment times are stored as clinic local wall-clock time while audit timestamps are stored in UTC. SQLite paths resolve against the content root, composite indexes accelerate range and queue queries, and Development startup automatically backs up SQLite (`backups/`) before applying pending migrations.
- **Staff Calendar (`/Calendar`):** CSS Grid day and week views for Admin and Staff (plus doctor-scoped "My Calendar" for Doctors) with Previous, Today, and Next controls, date picker, and optional cancelled-visit toggle. Day view renders one column per active doctor across clinic hours (08:00–17:00); Week view displays Monday–Sunday for a selected doctor. Shows appointments (patient, service, icon+text status badge) and unavailable blocks (breaks, leave, holidays, non-working hours). Clicking an open slot prefills the booking form; clicking an appointment opens its details. Below 768px, switches to a single-doctor chronological agenda list.
- **Doctor Role & Doctor Accounts (`/DoctorAccounts`):** Dedicated `Doctor` role with nullable unique `UserId` on `Doctor`. Admin creates doctor login accounts linked to existing doctor records and can deactivate or reactivate them just like Staff accounts. Doctors have a dedicated dashboard (own Today's Schedule and Upcoming Appointments with patient name, contact, and reason), doctor-scoped calendar and queue views, and can advance their own visits (`Start Consultation`, `Complete`, `No-Show`), while strictly blocked from schedules, patient profiles, and other doctors' data.
- **Check-In & Live Queue Board (`/Queue`):** Adds `Arrived` and `In Consultation` statuses while keeping existing integer values intact. Enforces strict workflow transitions (`Confirmed -> Arrived` by Staff on clinic day only, `Arrived -> In Consultation` by Staff or that doctor, `In Consultation -> Completed`, and `Confirmed -> No-Show` only after start time + configurable 15-minute grace period), assigning serialized per-doctor per-day queue numbers across Manila midnight and recording arrival and consultation-start timestamps. Live "Waiting Now" (Staff) and "My Queue" (Doctor) boards refresh every 20 seconds via vanilla `fetch` polling, display per-patient and longest waiting times, and email patients when they become next in line without ever blocking transitions if SMTP fails.
- **Patient Conveniences (`.ics`, Family Members, Waitlist):**
  - **Add to Calendar:** Confirmed appointments provide an RFC 5545 `.ics` download with `Asia/Manila` `VTIMEZONE`, unique `UID`, clinic name, and booking reference.
  - **Family Members (`/Account/Family`):** Patient accounts can add dependents (child, parent, spouse, etc.) without separate logins, choose **"Who is this for?"** when booking, and manage only their own profile and dependents. Reminders and notifications always route to the account's email, while Staff can see which account a dependent belongs to.
  - **Waitlist (`/Waitlist`):** When no slots are open for a doctor, service, and date, patients can join the waitlist. Cancellations or declines notify every matching waitlist entry whose service duration fits the freed slot; first to book wins under existing conflict checks. Entries expire automatically when the clinic date passes, and patients can leave the waitlist anytime.
- **Admin Reports (`/Reports`):** Admin-only operational analytics with a date range filter (default: last 30 days in clinic time) and quick presets (7d, 30d, 90d). Displays summary KPI cards (total appointments, completion/cancellation/no-show rates, average rating), average and longest waiting times from check-in data, four inline SVG / CSS charts (appointments per day or week, status breakdown, busiest weekday × hour heatmap, doctor utilization), accessible HTML table alternatives, empty states, and a PII-free CSV export of all summary tables. **Note on group sessions:** Each booked seat in a group session is stored as an individual `Appointment` and counts as one appointment in the reports.
- **Doctor Profiles & Search Directory (`/Doctors/Directory`, `/Doctors/Profile/{id}`, `/Doctors/MyProfile`):** Doctors include a short bio (up to 600 chars), languages spoken, optional consultation fee (PHP), an "accepting new patients" flag, and initials avatars. Admin edits all fields; doctors edit only their own bio, languages, and accepting-new-patients flag. Logged-in users search active doctors by name and filter by specialty, language, minimum rating, sort order, and "has openings in the next 7 days", with page-scoped next available slot calculation and a "Book with this doctor" shortcut.
- **Ratings & Post-Visit Feedback (`/Feedback`):** After an appointment becomes `Completed`, its patient (or dependent's guardian) can submit one 1–5 star rating and optional comment (up to 500 chars) within 14 days, triggered by a post-visit feedback notification. Doctor profiles display `"New"` until 3 reviews exist, then show the average rating, review count, and recent visible comments labeled `"Verified patient"`. Doctors view their own feedback on the dashboard (read-only); Admin moderates all feedback with audited hide/unhide reasons and filters/sorts doctor ratings in `/Reports`.
- **Per-Service Booking Rules (`/ClinicServices`):** Admin configures each service with patient audience (`Anyone`, `New patients only`, or `Returning patients only` evaluated per patient record), allowed doctors, minimum-notice and maximum-advance overrides, approval mode (`Needs staff approval` vs `Confirms automatically`), patient self-booking on/off, and an optional active-booking cap per patient. Enforced server-side during slot lookup and inside the booking transaction; Staff/Admin can override audience or notice rules only by entering a reason recorded in Status History.
- **Group Appointments (`/GroupSessions`):** Admin and Staff can schedule multi-seat group sessions for services marked as group services, view seat counts (`2 of 8`) on Staff and Doctor calendars, and cancel sessions (automatically cancelling all seats and notifying attendees). Patients and family dependents book individual seats subject to serialized capacity, one-seat-per-patient-per-session, and existing overlap rules; full sessions offer the waitlist. Each checked-in seat appears as its own appointment on the queue board. **Note on reports:** Each booked seat in a group session is stored as an individual `Appointment` and counts as one appointment in the reports.
- **Telehealth (Link-Based):** Services support `In-person` or `Online` mode. Doctors and Staff attach a validated `https` meeting link (max 500 chars, never written to logs) visible only to that appointment's patient/guardian, doctor, Staff, and Admin. Patients see a **Join** button only when `Confirmed` from 15 minutes before start until end time; missing links show `"The doctor will add the link soon"` and trigger a 24-hour reminder to the doctor. Online visits skip the physical queue board (`Confirmed -> In Consultation -> Completed` directly, with the same No-Show grace rule).
- **Packages & Memberships (`/Packages`, `/Packages/Templates`, `/Packages/MyPackages`):** Admin defines package templates (name, session count, validity days, covered services, active flag). Staff and Admin assign packages to individual patient records after offline payment, recording who assigned them and when. Patients view remaining sessions and expiry dates and can select **"Use my package"** during booking; sessions are reserved on booking (serialized inside the transaction), consumed on `Completed`, released on `Cancelled`/`Declined`, and preserved on `No-Show` by default (`Clinic:ConsumePackageSessionOnNoShow`). Packages are not shared across dependents; Admin can cancel a package with a reason.
- **Notification Preferences (`/Account/Notifications`):** Every role has a preferences page listing only the event types applicable to that role with per-channel **Email** and **Push** switches. Existing users keep default-on behavior with no saved rows. Essential clinic events (`Appointment confirmed`, `Appointment declined`, `Appointment cancelled by clinic`, `Appointment rescheduled by clinic`, and `Group session cancelled`) are locked so all channels cannot be turned off. `NotificationService` checks preferences before sending across V4–V7 events, and dependents follow their guardian account's preferences.
- **Doctor Schedules, Services, Workflow & Reminders:** Admin-managed weekly working hours, breaks, leave, clinic holidays (with affected-appointment warnings), clinic services (15–120 min), `CB-XXXX-XXXX` booking references, chronological Status History, MailKit SMTP notifications, and a resilient 24-hour reminder background service.

## Tech Stack

- .NET 10 / ASP.NET Core Razor Pages
- ASP.NET Core Identity 10
- Entity Framework Core 10 + SQLite
- MailKit 5
- Bootstrap 5 + CSS Grid + Inline SVG (no external chart or calendar libraries)
- xUnit

## Roles

| Role | Access |
|---|---|
| **Admin** | Full access: dashboard, `/Calendar`, `/Queue`, `/Reports` (with rating filter/sort & PII-free CSV export), `/Feedback` moderation, `/GroupSessions`, `/Packages` & `/Packages/Templates`, appointments, patients, doctors (profiles, CRUD, schedules & leave), clinic services (with booking rules, group & online modes), holidays, Staff/Doctor accounts, and `/Account/Notifications` |
| **Staff** | Dashboard, `/Calendar`, `/Queue`, `/GroupSessions` (create/cancel), `/Packages` (assign offline packages), manage patients (link logins & view dependents), confirm/decline/check-in/start/complete/no-show/cancel appointments, add telehealth links, override audience/notice rules with reason, read-only doctors, and `/Account/Notifications` |
| **Doctor** | Doctor dashboard (today + upcoming + recent patient feedback), `/Doctors/MyProfile` (edit own bio, languages, accepting-new-patients), own `/Calendar` & `/Queue`, own `/Appointments` (add telehealth links, `Start Consultation`, `Complete`, `No-Show`), `/Doctors/Directory`, and `/Account/Notifications` |
| **Patient** | Self-register, `/Doctors/Directory` & `/Doctors/Profile/{id}`, `/Account/Family` dependents, `/Appointments/Create` (rules + `"Use my package"`), `/GroupSessions` (book seats), `/Packages/MyPackages`, `/Waitlist`, `.ics` download, post-visit feedback (14-day window), online visit Join link, reschedule/cancel up to 24h before, and `/Account/Notifications` |

## Setup

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- EF Core CLI tool (optional for manual migrations): `dotnet tool install --global dotnet-ef`

### 1. Clone & restore

```powershell
git clone https://github.com/ewaydionjosh335-beep/clinic-booking.git
cd clinic-booking
dotnet restore
```

*(In `Development`, pending EF Core migrations are applied automatically on startup after creating a SQLite backup in `backups/`.)*

### 2. Configure `dotnet user-secrets` (optional for startup, required for demo logins)

Never commit passwords or SMTP credentials to `appsettings.json` or Git. If omitted, the app still starts cleanly in `Development`, logs startup warnings skipping the unconfigured demo accounts, and allows registering a new Patient at `/Account/Register`.

```powershell
# Demo accounts (passwords need >= 6 chars with uppercase, lowercase, number, and symbol)
dotnet user-secrets set "SeedUsers:AdminPassword" "<DEMO_ADMIN_PASSWORD>"
dotnet user-secrets set "SeedUsers:StaffPassword" "<DEMO_STAFF_PASSWORD>"
dotnet user-secrets set "SeedUsers:DoctorPassword" "<DEMO_DOCTOR_PASSWORD>"
dotnet user-secrets set "SeedUsers:PatientPassword" "<DEMO_PATIENT_PASSWORD>"

# Optional local SMTP test inbox (e.g. Mailpit, Papercut, Mailtrap, or Ethereal)
dotnet user-secrets set "Smtp:Host" "<SMTP_HOST>"
dotnet user-secrets set "Smtp:Port" "<SMTP_PORT>"
dotnet user-secrets set "Smtp:UseSsl" "false"
dotnet user-secrets set "Smtp:Username" "<SMTP_USERNAME>"
dotnet user-secrets set "Smtp:Password" "<SMTP_PASSWORD>"
dotnet user-secrets set "Smtp:FromName" "ClinicBooking"
dotnet user-secrets set "Smtp:FromAddress" "noreply@clinic.example"
```

### 3. Clinic configuration (`appsettings.json`)

Default clinic policy settings can be adjusted under the `"Clinic"` section of `appsettings.json`:

```json
"Clinic": {
  "TimeZoneId": "Asia/Manila",
  "MinimumNoticeMinutes": 120,
  "BookingWindowDays": 60,
  "SlotIntervalMinutes": 15,
  "PatientModifyCutoffHours": 24,
  "NoShowGracePeriodMinutes": 15,
  "ConsumePackageSessionOnNoShow": false,
  "ReminderLeadHours": 24,
  "ReminderPollIntervalMinutes": 5
}
```

### 4. Run the app, reset demo data, and run tests

```powershell
# Run web app (Development mode applies migrations with backup + seeds demo data once)
dotnet run

# Or run with HTTPS enabled
dotnet run --launch-profile https

# Development-only: back up SQLite and reset demo schedules/leaves/holidays/waitlist/appointments with fresh dates
# (prompts to type RESET; refuses to run outside Development)
dotnet run -- --reset-demo-data

# Run automated xUnit test suite
dotnet test tests/ClinicBooking.Tests/ClinicBooking.Tests.csproj
```

Open http://localhost:5291 (or https://localhost:7109 when using `--launch-profile https`).

## How to Run the Demo

When running in `Development` with the four `SeedUsers:*` secrets configured, the app seeds 3 doctors (with bios, languages, consultation fees, weekly working hours, breaks, and a sample leave), 5 base patients plus 1 sample dependent (`Leo Carter`, child of Liam Carter), 7 active clinic services (covering clinic defaults, returning-only auto-confirm, notice/active-limit rules, doctor-restricted specialist care, an online telehealth service, a group workshop service, and a staff-only service), 1 upcoming group session (`Diabetes & Nutrition Group Workshop`, `2 of 8` seats booked), 1 package template (`Wellness 5-Visit Care Pack`) assigned to Liam Carter with `3 of 5` remaining sessions, 4 post-visit ratings/reviews (Dr. Clara Reyes `4.7 / 5` from 3 reviews; Dr. Marcus Chen `New` with 1 review), a clinic holiday, 1 active waitlist entry, 16 sample appointments covering all 7 statuses plus an online visit with an `https` meeting link and group seats, and four demo accounts:

- **Admin:** `admin@clinic.example`
- **Staff:** `staff@clinic.example`
- **Doctor:** `clara.reyes@clinic.example` (linked to Dr. Clara Reyes)
- **Patient:** `liam.carter@example.com` (linked to Liam Carter)

Suggested walkthrough:

1. **Admin (`admin@clinic.example`):** Open **Manage → Reports** (`/Reports`) to inspect KPI cards, wait times, SVG charts, heatmap, table alternatives, and PII-free CSV export; open **Manage → Doctor Accounts** (`/DoctorAccounts`) to link, deactivate, or reactivate physician logins; manage schedules, services, holidays, and staff accounts.
2. **Staff (`staff@clinic.example`):** Open **Calendar** (`/Calendar`) to switch between Day and Week views, inspect breaks/leave/holidays, and click open slots to prefill bookings. Open **Queue** (`/Queue`) to check in today's Confirmed visits, monitor waiting times and `Next in line` indicators, and start/complete consultations. Check `/Patients` to see dependent ownership (`Account: liam.carter@example.com`).
3. **Doctor (`clara.reyes@clinic.example`):** Review own Today's Schedule and Upcoming Appointments on the Dashboard, open **My Queue** (`/Queue`) and **My Calendar** (`/Calendar`), start/complete own visits, and verify `/Reports`, `/Doctors/Schedule/1`, and `/Patients/Details/1` show **Access Denied**.
4. **Patient (`liam.carter@example.com`):** Open **Family** (`/Account/Family`) to manage dependents, book for yourself or a dependent via **"Who is this for?"** on `/Appointments/Create`, check **Waitlist** (`/Waitlist`), and download `.ics` calendar files on Confirmed appointments.
5. **Mobile check:** Use DevTools Device Toolbar (`Ctrl+Shift+M`) at `360px` width to verify the single-doctor calendar agenda, stacked card tables, collapsible navigation, and full-width `>= 44px` controls with zero horizontal scrolling.

## Screenshots

### V7 Patient Experience & Service Features

#### Doctor Directory & Search (`/Doctors/Directory`)
![Doctor Directory](docs/screenshots/doctor-directory.png)
*Searchable doctor directory with specialty, language, rating, sort, and 7-day-openings filters, initials avatars, consultation fees, ratings (`4.7 (3)` vs `New`), and page-scoped next available slots.*

#### Doctor Profile & Verified Reviews (`/Doctors/Profile/1`)
![Doctor Profile](docs/screenshots/doctor-profile.png)
*Doctor profile page displaying bio, spoken languages, consultation fee, average rating, recent `"Verified patient"` reviews, and the `"Book with this doctor"` CTA.*

#### Admin Feedback Moderation (`/Feedback`)
![Feedback Moderation](docs/screenshots/feedback-moderation.png)
*Admin-only moderation queue with summary KPIs, doctor/rating/visibility filters, and audited Hide/Unhide controls with required reasons.*

#### Group Session Details & Seat Booking (`/GroupSessions/Details/1`)
![Group Session](docs/screenshots/group-session.png)
*Upcoming group session showing seat availability (`2 of 8`, `6 seats remaining`), clinic rules, and the patient/dependent seat booking form.*

#### Online Telehealth Visit (`/Appointments/Details`)
![Online Visit](docs/screenshots/online-visit.png)
*Confirmed online appointment displaying the `Online` visit mode badge, meeting-link status and 15-minute Join window guidance, and status history.*

#### Patient Packages & Remaining Sessions (`/Packages/MyPackages`)
![Patient Packages](docs/screenshots/packages.png)
*Patient package overview showing `Wellness 5-Visit Care Pack` with `3 of 5 remaining` sessions, covered services, expiry date, and offline assignment audit metadata.*

#### Notification Preferences (`/Account/Notifications`)
![Notification Preferences](docs/screenshots/notification-preferences.png)
*Role-scoped notification preferences with per-channel Email and Push switches and locked essential clinic updates.*

### Staff Calendar (Day View — Desktop)
![Staff Calendar](docs/screenshots/staff-calendar.png)
*CSS Grid day view with one column per active doctor, clinic hours (08:00–17:00), appointments with icon+text status badges, unavailable blocks (breaks and non-working hours), and clickable open slots.*

### Live Check-In & Waiting Queue Board (Staff)
![Queue Board](docs/screenshots/queue-board.png)
*Live "Waiting Now" board refreshed every 20 seconds, showing Waiting/In Consultation/Longest Wait summary cards, queue numbers, `Next in line` badges, per-patient wait times, and one-click check-in and consultation actions.*

### Doctor Dashboard
![Doctor Dashboard](docs/screenshots/doctor-dashboard.png)
*Doctor-scoped dashboard showing only Dr. Clara Reyes's Today's Schedule and Upcoming Appointments with patient contact details, visit reasons, status badges, and permitted outcome actions.*

### Admin Reports & Analytics
![Admin Reports](docs/screenshots/admin-reports.png)
*Admin-only `/Reports` with clinic-time date range presets, KPI cards, check-in waiting time averages, inline SVG volume/status/utilization charts, weekday × hour heatmap, table alternatives, and PII-free CSV export.*

### Mobile Calendar Agenda & Responsive Views (360px Width)
| Mobile Calendar Agenda (360px) | Patient Dashboard (360px) | Slot Booking (360px) |
|---|---|---|
| ![Mobile Calendar Agenda](docs/screenshots/mobile-agenda-360px.png) | ![Mobile Patient Dashboard](docs/screenshots/mobile-patient-dashboard-360px.png) | ![Mobile Slot Booking](docs/screenshots/mobile-slot-booking-360px.png) |

*Mobile-first 360px layout: calendar switches below 768px to a single-doctor chronological agenda list with doctor selector, tappable appointment cards, unavailable blocks, and zero horizontal scrolling.*

### Earlier Operational Views
| Admin Dashboard | Staff Dashboard | Appointment Details & History |
|---|---|---|
| ![Admin Dashboard](docs/screenshots/admin-dashboard.png) | ![Staff Dashboard](docs/screenshots/staff-dashboard.png) | ![Appointment Details & Status History](docs/screenshots/appointment-details-workflow.png) |

## Known Limitations

- **Local prototype only:** Built for local single-instance SQLite + optional local SMTP. It is not hardened for multi-instance cloud deployment, HIPAA/privacy compliance, or production PHI storage.
- **No real payments:** Package assignments are recorded offline by Staff/Admin after external payment; there is no online checkout, payment gateway, invoicing, or billing integration.
- **Link-based telehealth only:** Online visits rely on external `https` meeting URLs pasted by doctors or staff; there is no built-in WebRTC video/audio calling or screen sharing.
- **No SMS (and no live push gateway):** Notification delivery uses MailKit SMTP email only. Per-channel email and push preferences are stored and enforced in `NotificationService`, while SMS and external browser/mobile push delivery are not included.
- **No EHR or prescriptions:** Medical records, clinical notes, lab integrations, and e-prescribing are intentionally out of scope.
- **Queue polling instead of push:** The `/Queue` board uses simple 20-second `fetch` polling rather than SignalR/WebSockets (so updates appear within 20 seconds or immediately on clicking **Refresh now**).
- **In-process background reminders:** The 24-hour reminder and missing-telehealth-link jobs run in a `BackgroundService` inside the web app process, so reminders fire while the app is running (missed due reminders send on next startup if still inside the window).
- **Account lifecycle:** Does not include self-service email verification, password reset emails, or multi-factor authentication.
- **Single clinic & static clinic hours:** Configured for one clinic location and fixed 08:00–17:00 Monday–Saturday clinic hours in one configured time zone (`Asia/Manila` default).

## License

This project is licensed under the [MIT License](LICENSE).
