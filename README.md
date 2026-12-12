# ClinicBooking

ClinicBooking is a **local clinic booking prototype** built with ASP.NET Core Razor Pages, EF Core, SQLite, ASP.NET Core Identity, MailKit, and Bootstrap 5. It models realistic clinic scheduling across **Admin**, **Staff**, and **Patient** roles — including clinic time zone handling (`Asia/Manila`), doctor weekly schedules and breaks, leave and clinic holidays, service-based slot booking, pending/confirmation workflows with status history, and automated 24-hour email reminders.

*Built with AI assistance as a full-stack ASP.NET Core portfolio project.*

> **Local Prototype & Privacy Notice:** This project is a **local prototype**, not a production clinical system. It does **not** include cloud hosting, online payments, or SMS messaging. **Use fake data only — never enter or store real patient data (PHI/PII).**

## Features

- **Clinic Time Zone & Safe Database Handling:** `ClinicClock` (backed by `TimeProvider`, configurable via `Clinic:TimeZoneId`, default `Asia/Manila`) governs all business rules, dashboards, seeding, and validation. Appointment times are stored as clinic local wall-clock time while audit timestamps are stored in UTC. Client-side validation evaluates times in the clinic's time zone (independent of the user's device time zone). The SQLite path resolves against the content root, composite indexes speed up schedule queries, and Development startup automatically backs up SQLite (`backups/`) before applying pending migrations.
- **Doctor Schedules, Leave & Clinic Holidays (Admin):** Configure weekly working hours and optional break times per doctor inside clinic hours (Monday–Saturday, 8:00 AM–5:00 PM), schedule single- or multi-day doctor leave, and manage clinic-wide holidays. Changes warn about affected upcoming appointments with direct View/Reschedule links and **never cancel appointments silently**.
- **Services & Slot-Based Booking:** Admin manages clinic services (name, 15–120 minute duration, active flag; existing appointments remain valid without a service). Patients book and reschedule by choosing **Service → Doctor → Date → Available Time Slot** (no typing of start/end times). Slots respect doctor schedules, breaks, leave, holidays, existing bookings, a configurable **2-hour minimum notice**, and a **60-day booking window**, with full server-side rechecks inside a SQLite `BEGIN IMMEDIATE` transaction.
- **Booking Workflow & Status History:** Five statuses (**Pending**, **Confirmed**, **Completed**, **Cancelled**, **No-Show**) with cryptographically random unique booking references (`CB-XXXX-XXXX`). Patient bookings start as **Pending** and hold the slot until Staff **Confirm** or **Decline** (with a required reason that releases the slot). Patients can only cancel or reschedule up to **24 hours before** (configurable), and patient reschedules return to **Pending**. Every transition is recorded in **Status History** (*who, what, when*, and notes).
- **Email Notifications & 24-Hour Reminders:** Optional MailKit SMTP emails on **request**, **confirmation**, **decline** (with reason), **reschedule**, and **cancellation**, plus a resilient background hosted service that emails a reminder **24 hours before Confirmed appointments** — persisted in SQLite so reminders are never sent twice across restarts, automatically reset when rescheduled, and isolated so SMTP failures never crash the app.
- **Authentication, Authorization & Data Isolation:** ASP.NET Core Identity with 5-attempt lockout, patient self-registration, manual Staff/Admin account linking, strict role checks on every handler, and server-side patient isolation (other patients' details are never exposed in conflict messages).
- **Mobile-Responsive UI:** Designed for 360px width first (`>= 44px` touch targets, collapsible navbar with Admin `Manage` dropdown, stacked card tables below 768px, responsive slot picker grid, zero horizontal scrolling).

## Tech Stack

- .NET 10 / ASP.NET Core Razor Pages
- ASP.NET Core Identity 10
- Entity Framework Core 10 + SQLite
- MailKit 5
- Bootstrap 5 + jQuery Validation (unobtrusive)
- xUnit

## Roles

| Role | Access |
|---|---|
| **Admin** | Full access: dashboard (including Pending Requests), appointments (book/confirm/decline/complete/no-show/cancel), patients, doctors (CRUD + weekly schedules & leave), clinic services, clinic holidays, and Staff account management |
| **Staff** | Dashboard (including Pending Requests), manage patients (including linking logins), confirm/decline/reschedule/complete/no-show/cancel appointments, and view doctors and their schedules read-only |
| **Patient** | Self-register, view/edit own profile, book via service/doctor/date/slot picker (starts as Pending), view own booking reference & status history, and reschedule (returns to Pending) or cancel own appointments at least 24 hours in advance |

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

Never commit passwords or SMTP credentials to `appsettings.json` or Git. If omitted, the app still starts cleanly in `Development`, logs startup warnings skipping the seeded demo accounts, and allows registering a new Patient at `/Account/Register`.

```powershell
# Demo accounts (passwords need >= 6 chars with uppercase, lowercase, number, and symbol)
dotnet user-secrets set "SeedUsers:AdminPassword" "<DEMO_ADMIN_PASSWORD>"
dotnet user-secrets set "SeedUsers:StaffPassword" "<DEMO_STAFF_PASSWORD>"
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

# Development-only: back up SQLite and reset demo schedules/leaves/holidays/appointments with fresh dates
# (prompts to type RESET; refuses to run outside Development)
dotnet run -- --reset-demo-data

# Run automated xUnit test suite
dotnet test tests/ClinicBooking.Tests/ClinicBooking.Tests.csproj
```

Open http://localhost:5291 (or https://localhost:7109 when using `--launch-profile https`).

## How to Run the Demo

When running in `Development` with the three `SeedUsers:*` secrets configured, the app seeds 3 doctors (with weekly working hours, lunch breaks, and a sample leave), 5 patients, 4 active clinic services, a sample clinic holiday, 8 sample appointments covering all 5 statuses (`Pending`, `Confirmed`, `Completed`, `Cancelled`, `No-Show`) with status history, and three demo accounts:

- **Admin:** `admin@clinic.example`
- **Staff:** `staff@clinic.example`
- **Patient:** `liam.carter@example.com` (linked to Liam Carter)

Suggested walkthrough:

1. **Admin (`admin@clinic.example`):** Review Pending Booking Requests and Today's Schedule on the Dashboard. Open **Doctors → Schedule** to adjust weekly working hours, break times, or doctor leave (observe affected-appointment warnings without silent cancellations), and open **Manage → Services / Holidays / Staff Accounts**.
2. **Staff (`staff@clinic.example`):** Confirm Admin-only menus are hidden and `/ClinicServices` or `/Doctors/Schedule/1` redirect to **Access Denied**. Open a Pending request via **Review / Decline** to inspect the booking reference, confirm or decline with a reason, mark a confirmed visit **Completed** or **No-Show**, and check **Status History** and **24h Reminder** status.
3. **Patient (`liam.carter@example.com` or register at `/Account/Register`):** Open **Book Appointment** and book via **Service → Doctor → Date → Available Time Slot** (no typing of start/end times; breaks, leave, holidays, existing bookings, 2h notice, and 60-day window are enforced). Observe the generated `CB-XXXX-XXXX` reference and `Pending` status, test rescheduling (returns to `Pending`) and the 24-hour cutoff, and verify `/Patients` and `/Doctors` show **Access Denied**.
4. **Mobile check:** Open DevTools Device Toolbar (`Ctrl+Shift+M`) at `360px` width to verify the collapsible navbar, 2-column slot picker grid, stacked card tables, and full-width touch buttons with zero horizontal scrolling.

## Screenshots

### Admin Dashboard (Pending Requests & Today's Schedule)
![Admin Dashboard](docs/screenshots/admin-dashboard.png)
*Admin dashboard with Pending Booking Requests queue, Today's Schedule across statuses, stat cards, and the Manage dropdown (Services, Holidays, Staff Accounts).*

### Doctor Weekly Schedule, Breaks & Leave (Admin)
![Doctor Schedule & Leave](docs/screenshots/doctor-schedule.png)
*Per-doctor working hours and optional break times validated strictly inside clinic hours (Asia/Manila), plus leave management with affected-appointment warnings.*

### Staff Dashboard
![Staff Dashboard](docs/screenshots/staff-dashboard.png)
*Staff operational view with Pending Requests review queue, Today's Schedule, and Admin-only management links hidden.*

### Appointment Workflow, Booking Reference & Status History
![Appointment Details & Status History](docs/screenshots/appointment-details-workflow.png)
*Pending booking detail view showing the unique `CB-XXXX-XXXX` reference, Confirm/Decline (with reason) controls, 24h Reminder status, and chronological Status History.*

### Patient Dashboard
![Patient Dashboard](docs/screenshots/patient-dashboard.png)
*Patient portal showing upcoming Pending/Confirmed visits with booking references and 24-hour cutoff enforcement, plus Appointment History.*

### Patient Slot-Based Booking (Desktop)
![Patient Slot Booking](docs/screenshots/patient-slot-booking.png)
*Patient flow: choose Service, Doctor, Date, and click an available time slot (automatically excluding lunch break 12:00–13:00, leave, holidays, existing bookings, and notice window).*

### Mobile Views (360px Width)
| Patient Dashboard (360px) | Slot Booking (360px) | Appointments Cards (360px) |
|---|---|---|
| ![Mobile Patient Dashboard](docs/screenshots/mobile-patient-dashboard-360px.png) | ![Mobile Slot Booking](docs/screenshots/mobile-slot-booking-360px.png) | ![Mobile Appointments](docs/screenshots/mobile-appointments-360px.png) |

*Mobile-first 360px layout with collapsible navigation, responsive 2-column slot grid, stacked card tables, and zero horizontal scrolling.*

## Prototype Limitations / Future Improvements

- **Local prototype only:** Uses local SQLite and optional SMTP; does not include hosted cloud infrastructure, payment processing, or SMS alerts.
- **Email confirmation & password reset:** Add verified email confirmation on registration and self-service password reset tokens.
- **Multi-clinic / calendar integrations:** Support multiple clinic locations and iCalendar (`.ics`) invites.

## License

This project is licensed under the [MIT License](LICENSE).
