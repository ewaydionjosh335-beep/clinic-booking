# ClinicBooking — Phases 1–8 Build Summary

Built an ASP.NET Core 10 Razor Pages clinic appointment booking app with EF Core, SQLite, MailKit, Bootstrap 5, and xUnit. Fake data only; no authentication.

## Phases & Commits

1. **Models & Database** (`8b1f1bb`)
   - Added `Patient`, `Doctor`, `Appointment`, `AppointmentStatus`, and `AppDbContext`.
   - Configured `DeleteBehavior.Restrict` on `Patient` and `Doctor` foreign keys.
   - Added SQLite connection string (`clinic.db`), `*.db*` entries in `.gitignore`, `InitialCreate` migration, and seed data (3 doctors, 5 patients).
2. **Patient CRUD** (`832eb0c`)
   - Added `PatientService` and `Pages/Patients` (`Index`, `Create`, `Details`, `Edit`, `Delete`).
   - Added search by name or email and blocked deletion with a warning when appointments exist.
3. **Doctor CRUD** (`406895b`)
   - Added `DoctorService` (including `GetActiveAsync()`) and `Pages/Doctors` CRUD pages.
   - Added `IsActive` status toggle and delete guard when appointments exist.
4. **Appointment CRUD** (`f520162`)
   - Added `AppointmentService` and `Pages/Appointments` (`Index`, `Create`, `Details`, `Edit`, `Reschedule`).
   - Added patient and active-only doctor dropdowns, inactive-doctor booking guard, Complete/Cancel actions, and date/doctor/status filters.
5. **Validation** (`0be7a69`)
   - Added `ClinicValidationService`, `NotInFutureDateAttribute`, model DataAnnotations, and `wwwroot/js/clinic-validation.js`.
   - Enforced required fields, max lengths, email/phone format, non-future DOB, future start times, 15–120 min duration, and clinic hours (Mon–Sat, 8:00 AM–5:00 PM) on both client and server.
6. **Availability Conflicts** (`41d84c1`)
   - Added `AvailabilityService` (`newStart < existingEnd && newEnd > existingStart`).
   - Blocked doctor and patient overlaps, allowed back-to-back slots, ignored cancelled visits, excluded self on edit/reschedule, and wrapped check-and-save in a SQLite `BEGIN IMMEDIATE` write transaction.
   - Displayed conflicting time and remaining open slots on conflict.
7. **Email Notifications** (`9b81aba`)
   - Initialized `dotnet user-secrets` and added `IEmailService` + MailKit 5.1.0 `SmtpEmailService`.
   - Sent notifications on book, reschedule, and cancel; on SMTP failure, kept the appointment saved, logged the error, and showed a warning banner.
8. **Tests & Polish** (`8086d75`)
   - Excluded `tests/**` in `ClinicBooking.csproj` and added `tests/ClinicBooking.Tests` (xUnit).
   - Built Dashboard (`Pages/Index`) with today's schedule, stat cards, empty state, clean navbar, centralized alerts in `_Layout.cshtml`, and `README.md`.
- **Post-Phase 8 UI tweak (uncommitted):** Removed duplicate `+ Book Appointment` button from the navbar in `Pages/Shared/_Layout.cshtml`.

## Issues Hit & Fixed

- **`dotnet-ef` not on shell `PATH`:** Prepended `%USERPROFILE%\.dotnet\tools` when running EF Core commands.
- **Build file lock (`MSB3026`/`MSB3027`):** Running `ClinicBooking.exe` locked `bin\Debug\net10.0\ClinicBooking.exe`; stopped the process before building.
- **MailKit 5.1.0 API break (`CS1503`):** MailKit 5 replaced `SendAsync(MimeMessage, CancellationToken)` with `SendAsync(new SendRequest(message), CancellationToken)`.

## Testing Performed

- **Build:** `dotnet build ClinicBooking.csproj` — 0 warnings, 0 errors after every phase.
- **Database:** Verified SQLite schema, `ON DELETE RESTRICT` FKs, and seed row counts (`3` doctors, `5` patients) with `sqlite3`.
- **HTTP smoke tests (every phase):**
  - Verified all Razor Pages render cleanly (ISO dates/datetimes, dropdowns, search, filters, Dashboard).
  - Verified server-side POST validation rejections (future DOB, bad phone/email, Sunday, past time, <15 min, after 5:00 PM, end <= start).
  - Verified doctor/patient overlap rejection, available slots list, back-to-back allowance, cancelled exclusion, edit self-exclusion, and 2 concurrent POSTs producing only 1 booking.
  - Verified SMTP failure fallback (saved + warning shown) and live MailKit delivery against a local Python SMTP sink for book, reschedule, and cancel.
- **Automated xUnit suite:** `dotnet test tests/ClinicBooking.Tests/ClinicBooking.Tests.csproj` — **28/28 passed** (`ValidationTests`: 13, `AvailabilityTests` on in-memory SQLite: 15).
