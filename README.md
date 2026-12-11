# ClinicBooking

A lightweight clinic appointment booking web application built with ASP.NET Core Razor Pages, Entity Framework Core, SQLite, and MailKit.

> **Important Security & Privacy Notice:** This portfolio demo has **no login or authentication** and is intended for local demonstration only. **Do not enter or store real patient data (PHI/PII).** Use fake data only.

## Features

- **Dashboard:** Today's appointment schedule, quick stats (today's appointments, active doctors, registered patients), and quick Complete/Cancel actions.
- **Patients CRUD:** Create, view, edit, delete (blocked with a friendly message if appointments exist), and search by name or email.
- **Doctors CRUD:** Create, view, edit, delete (blocked if appointments exist), search by name/specialization/email, and toggle `IsActive` (inactive doctors cannot receive new bookings).
- **Appointments CRUD:** Book, list, filter (by date, doctor, and status), view details, edit, reschedule, mark completed, and cancel.
- **Client & Server Validation:** Required fields, maximum lengths, email/phone format, non-future date of birth, future booking/reschedule times, 15–120 minute duration, and clinic hours (Monday–Saturday, 8:00 AM–5:00 PM).
- **Availability Conflict Prevention:** Blocks overlapping bookings for both doctor and patient (`newStart < existingEnd && newEnd > existingStart`), allows back-to-back visits, ignores cancelled visits, excludes the current appointment on edit/reschedule, runs inside a SQLite `BEGIN IMMEDIATE` write transaction to prevent concurrent double-bookings, and lists remaining open slots on conflict.
- **Email Notifications:** Sends plain-text confirmation, reschedule, and cancellation emails via MailKit using SMTP settings from `dotnet user-secrets`; if SMTP fails, keeps the appointment saved, logs the error, and displays a warning.
- **Automated Tests:** xUnit suite covering validation rules, overlap logic, available slot computation, inactive doctor rejection, and email-failure resilience.

## Tech Stack

- .NET 10 / ASP.NET Core Razor Pages
- Entity Framework Core 10 + SQLite
- MailKit 5
- Bootstrap 5 + jQuery Validation (unobtrusive)
- xUnit

## Setup

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- EF Core CLI tool: `dotnet tool install --global dotnet-ef`

### Run locally

```powershell
# 1. Restore dependencies
dotnet restore

# 2. Apply migrations and create the local SQLite database (includes 3 fake doctors and 5 fake patients)
dotnet ef database update

# 3. Run the web app
dotnet run
```

Open http://localhost:5291 (or https://localhost:7109) in your browser.

### Run tests

```powershell
dotnet test tests/ClinicBooking.Tests/ClinicBooking.Tests.csproj
```

## Email Setup (`dotnet user-secrets`)

Never store SMTP credentials in `appsettings.json` or Git. Configure a test SMTP inbox (such as Mailtrap, Ethereal, or local Mailpit) with `dotnet user-secrets`:

```powershell
dotnet user-secrets set "Smtp:Host" "<SMTP_HOST>"
dotnet user-secrets set "Smtp:Port" "<SMTP_PORT>"
dotnet user-secrets set "Smtp:UseSsl" "false"
dotnet user-secrets set "Smtp:Username" "<SMTP_USERNAME>"
dotnet user-secrets set "Smtp:Password" "<SMTP_PASSWORD>"
dotnet user-secrets set "Smtp:FromName" "ClinicBooking"
dotnet user-secrets set "Smtp:FromAddress" "noreply@clinic.example"
```

If SMTP is not configured, bookings, reschedules, and cancellations still save normally and show a warning banner.

## Screenshots

> Replace the placeholders below with actual screenshots captured from your local run.

- **Dashboard (Today's Schedule):** `![Dashboard](docs/screenshots/dashboard.png)`
- **Appointments List & Filters:** `![Appointments](docs/screenshots/appointments.png)`
- **Conflict Warning & Available Slots:** `![Conflict and Available Slots](docs/screenshots/conflict-slots.png)`
- **Patients & Doctors Management:** `![Patients](docs/screenshots/patients.png)`
