# ClinicBooking

ClinicBooking is a **local clinic booking and operations prototype** built with ASP.NET Core Razor Pages, EF Core, SQLite, ASP.NET Core Identity, MailKit, and Bootstrap 5. It models day-to-day clinic scheduling and operations across **Admin**, **Staff**, **Doctor**, and **Patient** roles — including `Asia/Manila` time zone handling, doctor schedules and breaks, leave and clinic holidays, service-based slot booking, staff day/week calendars, check-in and live waiting queues, family dependents, waitlists, `.ics` calendar exports, automated 24-hour reminders, and Admin analytics reports.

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
- **Admin Reports (`/Reports`):** Admin-only operational analytics with a date range filter (default: last 30 days in clinic time) and quick presets (7d, 30d, 90d). Displays summary KPI cards (total appointments, completion/cancellation/no-show rates), average and longest waiting times from check-in data, four inline SVG / CSS charts (appointments per day or week, status breakdown, busiest weekday × hour heatmap, doctor utilization), accessible HTML table alternatives, empty states, and a PII-free CSV export of all summary tables.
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
| **Admin** | Full access: dashboard, `/Calendar`, `/Queue`, `/Reports` (with PII-free CSV export), appointments, patients, doctors (CRUD + weekly schedules & leave), clinic services, clinic holidays, Staff accounts, and Doctor accounts |
| **Staff** | Dashboard, `/Calendar`, `/Queue` ("Waiting Now" + check-in), manage patients (including linking logins and viewing dependent accounts), confirm/decline/check-in/start/complete/no-show/cancel appointments, and read-only doctors |
| **Doctor** | Doctor dashboard (own today + upcoming visits), own `/Calendar` (read-only), own `/Queue` ("My Queue"), own `/Appointments` list and details (with patient name, email, phone, reason), and status transitions (`Start Consultation`, `Complete`, `No-Show`) on own visits only |
| **Patient** | Self-register, view/edit own profile and dependents (`/Account/Family`), book via service/doctor/date/slot picker with "Who is this for?", join/leave `/Waitlist`, download `.ics` for Confirmed visits, and reschedule/cancel up to 24 hours before |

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

When running in `Development` with the four `SeedUsers:*` secrets configured, the app seeds 3 doctors (with weekly working hours, breaks, and a sample leave), 5 base patients plus 1 sample dependent (`Leo Carter`, child of Liam Carter), 4 active clinic services, a clinic holiday, 1 active waitlist entry, 11 sample appointments covering all 7 statuses (`Pending`, `Confirmed`, `Arrived`, `In Consultation`, `Completed`, `Cancelled`, `No-Show`) with live check-in queue data and status history, and four demo accounts:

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
- **No payments, EHR, or prescriptions:** Intentionally out of scope for this scheduling and clinic-operations prototype.
- **Queue polling instead of push:** The `/Queue` board uses simple 20-second `fetch` polling rather than SignalR/WebSockets (so updates appear within 20 seconds or immediately on clicking **Refresh now**).
- **Email-only notifications:** Notifications (booking updates, 24-hour reminders, next-in-line alerts, waitlist openings) use MailKit SMTP only; SMS and push notifications are not included.
- **In-process background reminders:** The 24-hour reminder job runs as a `BackgroundService` inside the web app process, so reminders fire while the app is running (missed due reminders send on next startup if still inside the window).
- **Account lifecycle:** Does not include self-service email verification, password reset emails, or multi-factor authentication.
- **Single clinic & static clinic hours:** Configured for one clinic location and fixed 08:00–17:00 Monday–Saturday clinic hours in one configured time zone (`Asia/Manila` default).

## License

This project is licensed under the [MIT License](LICENSE).
