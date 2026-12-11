# Clinic Appointment Booking System: Build Instructions

You are building a portfolio-quality clinic appointment booking system inside the existing `ClinicBooking` project.

## Current state
- ASP.NET Core Razor Pages project created with `dotnet new webapp`, targeting .NET 10
- Packages installed: `Microsoft.EntityFrameworkCore.Sqlite` (10.x), `Microsoft.EntityFrameworkCore.Design` (10.x), `MailKit`
- `dotnet-ef` is installed globally; Git is initialized with a .NET `.gitignore`

## Working rules
1. Build ONE phase at a time. After each phase, STOP and wait for me to reply "next".
2. Before ending a phase, run `dotnet build` and fix all errors and warnings you introduced.
3. At the end of each phase, report: files changed, how I can test it manually, and the exact result I should see.
4. After I confirm it works, commit with a clear message (for example `feat: add patient CRUD`) before starting the next phase.
5. Keep the stack: Razor Pages, EF Core, SQLite, MailKit, and the default Bootstrap. Ask before adding any other package.
6. Keep the code simple and readable. Business logic goes in `Services/`, not in page models.
7. Never put passwords or API keys in code, `appsettings.json`, or Git. Use `dotnet user-secrets`.
8. Use fake data only. Add `*.db`, `*.db-shm`, and `*.db-wal` to `.gitignore`.
9. When fixing an error, explain the cause in one or two sentences, then fix it. Do not rewrite unrelated code.

## Data model
- **Patient:** Id, FirstName, LastName, Email, Phone, DateOfBirth, CreatedAt
- **Doctor:** Id, FullName, Specialization, Email, IsActive
- **Appointment:** Id, PatientId, DoctorId, StartTime, EndTime, Reason, Status (Scheduled, Completed, Cancelled), CreatedAt

## Phases

### Phase 1: Models and database
Create the models, `AppDbContext`, relationships (restrict delete when appointments exist), SQLite connection string, the first migration, and seed data (3 fake doctors, 5 fake patients).

### Phase 2: Patient CRUD
List with search by name or email, create, details, edit, and delete with a confirmation page. If a patient has appointments, show a friendly message instead of deleting.

### Phase 3: Doctor CRUD
Same pattern as patients. Inactive doctors cannot receive new bookings.

### Phase 4: Appointment CRUD
Book, list, view, edit, reschedule, cancel, and mark as completed. Use dropdowns for patient and doctor. Filter the list by date, doctor, and status.

### Phase 5: Validation
Validate on both server and client:
- Required fields, maximum lengths, valid email and phone
- Date of birth cannot be in the future
- New or rescheduled appointments must be in the future
- End time must be after start time; duration is 15 to 120 minutes
- Clinic hours: Monday to Saturday, 8:00 AM to 5:00 PM

### Phase 6: Availability conflicts
Create an `AvailabilityService`.
- Two appointments overlap when `newStart < existingEnd && newEnd > existingStart`
- Block overlaps for the same doctor and for the same patient
- Ignore cancelled appointments, and exclude the current appointment when editing
- Back-to-back appointments are allowed
- Check and save inside one transaction so two requests cannot book the same slot
- Show a clear error with the conflicting time, and list available slots for the selected doctor and date

### Phase 7: Email notifications
Create `IEmailService` using MailKit.
- Send on booking, rescheduling, and cancellation
- Read SMTP settings from configuration and user-secrets
- If sending fails, keep the appointment saved, log the error, and show a warning
- Give me the exact `dotnet user-secrets` commands, with placeholders, for a test SMTP inbox

### Phase 8: Tests and polish
- Add an xUnit project in `tests/ClinicBooking.Tests` covering overlap and validation rules. Exclude `tests/**` from the web project (`DefaultItemExcludes`) so it still builds.
- Add a dashboard showing today's appointments, a clean navigation bar, success and error messages, and empty states
- Write `README.md` with features, tech stack, setup steps, user-secrets setup, screenshot placeholders, and a note that the app has no login and must not store real patient data
