# ClinicBooking V2: Login and Mobile-Responsive Demo

Phases 1–8 are complete (see `BUILD_SUMMARY.md`). Now add authentication, role-based access, and a mobile-friendly UI.

## Working rules
1. Build ONE phase at a time, then STOP and wait for me to reply "next".
2. Before ending a phase: `dotnet build` with 0 warnings and 0 errors, and all tests passing. Stop any running app first to avoid file locks.
3. Report the files changed, how to test manually, and the expected result. Commit after I confirm.
4. Keep Razor Pages, EF Core, SQLite, and Bootstrap 5. You may add the official ASP.NET Core Identity packages (10.x). Ask before adding anything else.
5. Add new migrations. Do not delete the database or rewrite existing migrations.
6. Never commit passwords or secrets. Use `dotnet user-secrets`. Use fake data only.
7. Do not break existing validation, conflict checks, email, or tests.

## Roles
| Role | Access |
|---|---|
| Admin | Everything, including managing doctors and staff accounts |
| Staff | Manage patients and appointments; view doctors |
| Patient | Register, edit own profile, book, view, reschedule, and cancel own appointments only |

## Before you start
Commit the pending navbar change.

### Phase 9: Authentication
- Add ASP.NET Core Identity with login, logout, and patient registration pages
- Seed the three roles, plus one demo Admin and one demo Staff account using passwords from user-secrets (skip seeding and log a warning if missing)
- Add a nullable, unique `UserId` to `Patient`. Registration creates a linked patient record
- If the email already belongs to a patient record, do NOT auto-link it; show a message to contact the clinic, and let Staff or Admin link it
- Enable account lockout after 5 failed attempts
- Give me the exact user-secrets commands

### Phase 10: Authorization
- Require login by default; allow anonymous access only to login, registration, error, and access-denied pages
- Enforce roles on page handlers, not just by hiding buttons
- Patients must not reach another patient's data by changing an Id in the URL or form. Never trust a PatientId posted by a patient
- Conflict messages shown to patients may show times, never other patients' details
- Patients may only reschedule or cancel future appointments and cannot mark them completed
- Add tests for these access rules

### Phase 11: Role-based experience
- Separate navigation and dashboard per role
- Patient: upcoming appointments, history, "Book appointment", and profile
- Admin: create and deactivate Staff accounts
- Friendly access-denied page

### Phase 12: Mobile responsive
- Design for 360px width first, then check 768px and desktop
- Collapsible navbar; show tables as stacked cards below 768px
- Full-width form fields and buttons on mobile, tap targets at least 44px
- No horizontal page scrolling on any page
- Check every page, including login, forms, filters, alerts, and empty states

### Phase 13: Demo polish
- Add realistic fake appointments for demo purposes (Development only, seeded once), plus one demo Patient account
- Update `README.md`: roles, setup, user-secrets, how to run the demo, and screenshot placeholders
- Run a full test of each role and report the results

Business logic goes in Services/, not in page models.
