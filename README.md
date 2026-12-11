# ClinicBooking

ClinicBooking is a mobile-responsive clinic appointment booking web application for managing doctors, patients, and clinic schedules across Admin, Staff, and Patient roles. It prevents overlapping bookings inside SQLite transactions, enforces server-side patient data isolation, and sends optional SMTP email notifications.

*Built with AI assistance as a full-stack ASP.NET Core portfolio project.*

> **Demo & Privacy Notice:** This is a portfolio demo application. **Use fake data only — do not enter or store real patient data (PHI/PII).**

## Features

- **Authentication & Lockout:** ASP.NET Core Identity login, logout, patient self-registration (creates a linked `Patient` profile), 5-attempt account lockout, and manual Staff/Admin linking for existing clinic patient records (no unsafe email auto-linking).
- **Role-Based Authorization & Data Isolation:** Login required by default (anonymous access only to Login, Register, Access Denied, and Error). Server-enforced roles on every handler; patients can only access their own profile and appointments, cannot tamper with posted `PatientId` or route IDs, can only cancel/reschedule future appointments, cannot mark visits completed, and never see other patients' details in conflict messages.
- **Role-Specific Dashboards & Navigation:** Dedicated navigation and dashboard views for Admin, Staff, and Patient, plus Admin Staff account creation and deactivation.
- **Patients, Doctors & Appointments CRUD:** Search patients/doctors, toggle doctor `IsActive` (blocks new bookings), filter appointments by date/doctor/status, and block deleting patients or doctors who have existing appointments.
- **Client & Server Validation:** Required fields, max lengths, valid email/phone, non-future DOB, future booking/reschedule times, 15–120 min duration, and clinic hours (Monday–Saturday, 8:00 AM–5:00 PM).
- **Conflict Prevention:** Blocks overlapping slots for both doctor and patient (`newStart < existingEnd && newEnd > existingStart`), allows back-to-back visits, ignores cancelled visits, excludes self on edit/reschedule, runs inside a SQLite `BEGIN IMMEDIATE` write transaction, and lists available slots on conflict.
- **Email Notifications:** MailKit SMTP notifications on booking, rescheduling, and cancellation; keeps appointments saved, logs errors, and shows a warning if SMTP fails.
- **Mobile-Responsive UI:** Designed for 360px width first (`>= 44px` tap targets, collapsible navbar, full-width mobile forms/buttons, stacked card tables below 768px, zero horizontal scrolling).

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
| **Admin** | Full access: dashboard, appointments, patients, doctors (CRUD), and creating/deactivating Staff accounts |
| **Staff** | Manage patients (including linking logins) and appointments; view doctors (read-only) |
| **Patient** | Self-register, view/edit own profile, book, view, reschedule, and cancel own future appointments only |

## Setup

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- EF Core CLI tool: `dotnet tool install --global dotnet-ef`

### 1. Clone, restore & apply database migrations

```powershell
git clone https://github.com/ewaydionjosh335-beep/clinic-booking.git
cd clinic-booking
dotnet restore
dotnet ef database update --project ClinicBooking.csproj
```

### 2. Configure `dotnet user-secrets` (optional for startup, required for demo logins)

Never commit passwords or SMTP credentials to `appsettings.json` or Git. If omitted, the app still starts cleanly in `Development`, logs startup warnings skipping the seeded demo accounts, and allows registering a new Patient at `/Account/Register`. To enable the seeded demo accounts (passwords require at least 6 characters with uppercase, lowercase, number, and symbol):

```powershell
# Demo accounts (skipped with a startup warning if omitted)
dotnet user-secrets set "SeedUsers:AdminPassword" "<DEMO_ADMIN_PASSWORD>"
dotnet user-secrets set "SeedUsers:StaffPassword" "<DEMO_STAFF_PASSWORD>"
dotnet user-secrets set "SeedUsers:PatientPassword" "<DEMO_PATIENT_PASSWORD>"

# Optional test SMTP inbox (e.g. Mailtrap, Ethereal, or local Mailpit)
dotnet user-secrets set "Smtp:Host" "<SMTP_HOST>"
dotnet user-secrets set "Smtp:Port" "<SMTP_PORT>"
dotnet user-secrets set "Smtp:UseSsl" "false"
dotnet user-secrets set "Smtp:Username" "<SMTP_USERNAME>"
dotnet user-secrets set "Smtp:Password" "<SMTP_PASSWORD>"
dotnet user-secrets set "Smtp:FromName" "ClinicBooking"
dotnet user-secrets set "Smtp:FromAddress" "noreply@clinic.example"
```

### 3. Run the app and tests

```powershell
# Run web app (Development mode seeds demo accounts + sample appointments once)
dotnet run

# Or run with HTTPS enabled
dotnet run --launch-profile https

# Run automated xUnit test suite
dotnet test tests/ClinicBooking.Tests/ClinicBooking.Tests.csproj
```

Open http://localhost:5291 (or https://localhost:7109 when using `--launch-profile https`).

## How to Run the Demo

When running in `Development` with the three `SeedUsers:*` secrets configured, the app seeds 3 doctors, 5 patients, sample past/today/future appointments (seeded once), and three demo accounts:

- **Admin:** `admin@clinic.example`
- **Staff:** `staff@clinic.example`
- **Patient:** `liam.carter@example.com` (linked to Liam Carter)

Suggested walkthrough:

1. **Admin (`admin@clinic.example`):** Review Today's Schedule and 4 stat cards on the Admin Dashboard, manage Doctors (try toggling `IsActive`), and open **Staff** to create and deactivate a staff account.
2. **Staff (`staff@clinic.example`):** Confirm **Staff** nav is hidden and `/Doctors/Create` redirects to **Access Denied**. Search Patients, open an unlinked patient's Details to try **Link Account**, book an appointment, and test a slot conflict to see remaining available windows.
3. **Patient (`liam.carter@example.com` or register a new email at `/Account/Register`):** View **Upcoming Appointments**, **Appointment History**, and **My Profile**. Try booking a slot overlapping another patient's booking with the same doctor (confirm only the time is shown, never the other patient's details), reschedule or cancel an upcoming visit, and try visiting `/Patients` or `/Doctors` to confirm **Access Denied**.
4. **Mobile check:** Open DevTools Device Toolbar (`Ctrl+Shift+M`) at `360px` width to see the collapsible navbar, stacked card tables, and full-width touch buttons.

## Screenshots

### Admin Dashboard
![Admin Dashboard](docs/screenshots/admin-dashboard.png)
*Admin overview with today's schedule, four clinic stat cards, and quick actions including doctor and staff management.*

### Staff Dashboard
![Staff Dashboard](docs/screenshots/staff-dashboard.png)
*Staff view with today's schedule, three operational stat cards, read-only doctor access, and admin-only navigation hidden.*

### Patient Dashboard
![Patient Dashboard](docs/screenshots/patient-dashboard.png)
*Patient portal showing upcoming appointments with reschedule/cancel actions, appointment history, and profile summary.*

### Blocked Double Booking & Available Slots
![Blocked Double Booking](docs/screenshots/blocked-double-booking.png)
*Overlapping booking blocked inside a SQLite transaction without exposing other patients' details, displaying remaining open slots for that doctor.*

### Mobile Views (360px Width)
| Patient Dashboard (360px) | Appointments Stacked Cards (360px) |
|---|---|
| ![Mobile Patient Dashboard](docs/screenshots/mobile-patient-dashboard-360px.png) | ![Mobile Appointments](docs/screenshots/mobile-appointments-360px.png) |

*Mobile-first 360px layout with collapsible navigation, full-width touch targets, and stacked card tables with zero horizontal scrolling.*

## Future Improvements

- **Email confirmation:** Require verified email addresses on patient registration before granting full account access.
- **Password reset:** Self-service forgot-password flow with time-limited Identity reset tokens delivered via SMTP.
- **Hosted demo:** Deploy a publicly accessible sandbox instance seeded with sample data and periodic database resets.

## License

This project is licensed under the [MIT License](LICENSE).
