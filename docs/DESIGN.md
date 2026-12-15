# ClinicBooking Design System

Design brief and token specification for the ClinicBooking Razor Pages + Bootstrap 5 web application.

## 1. Direction & Principles

- **Mode:** Operational product UI (`Operate` mode). Patients, staff, and clinic administrators arrive to complete concrete tasks—checking a next visit, booking a time slot, or confirming pending requests. Clarity, scannability, and earned familiarity outrank decorative flair.
- **Visual character:** Calm, clean, trustworthy modern healthcare. Soft cool-neutral surfaces (`#F6F8F9` canvas, `#FFFFFF` cards, `#EEF2F5` secondary tint), generous whitespace, crisp typography, and one confident deep clinical teal accent (`#0F766E`).
- **Explicit anti-patterns avoided:**
  - No default Bootstrap electric blue (`#0D6EFD` / `#1B6EC2`) or pink `<code>` tags (`#D63384`).
  - No purple/violet gradients, neon glows, or decorative glassmorphism.
  - No heavy dark borders around every box, no nested cards, and no one-sided accent stripe bars on rounded boxes.
  - No eyebrow/kicker labels stacked above headings—headings carry their own hierarchy.
  - No emojis as icons; all iconography is consistent inline SVG (1.75px stroke, `aria-hidden="true"` when decorative).
  - No CDN fonts, CDN icon packs, or additional CSS/JS frameworks.
- **Theme architecture:** Light theme only in V5, with all component styles reading semantic `--cb-*` custom properties in `wwwroot/css/site.css` (and mapped onto Bootstrap 5 `--bs-*` tokens). A future dark theme only requires a `[data-theme="dark"]` token override block.

## 2. Color Palette

Every foreground/background pair meets or exceeds WCAG 2.1 AA (`>= 4.5:1` for normal text and placeholders).

### Surfaces & Borders
| Token | Value | Role |
|---|---|---|
| `--cb-bg-canvas` | `#F6F8F9` | Page background canvas |
| `--cb-bg-surface` | `#FFFFFF` | Primary cards, forms, navbar, tables |
| `--cb-bg-subtle` | `#EEF2F5` | Table headers, secondary pills, quiet panels |
| `--cb-bg-hover` | `#F1F5F7` | Interactive row and control hover background |
| `--cb-border` | `#DCE4E8` | Default 1px structural border |
| `--cb-border-subtle` | `#E8EEF1` | Row dividers and internal hairlines |
| `--cb-border-strong` | `#BAC8D0` | Input borders on hover and secondary button borders |

### Typography Ink
| Token | Value | Contrast (on `#FFFFFF` / `#F6F8F9`) | Role |
|---|---|---|---|
| `--cb-text-primary` | `#132026` | 16.6:1 / 15.6:1 | Headings, primary data, labels |
| `--cb-text-secondary` | `#475963` | 7.3:1 / 6.9:1 | Subtitles, secondary descriptions |
| `--cb-text-muted` | `#566A75` | 5.7:1 / 5.3:1 | Metadata, captions, placeholders |

### Brand Accent (Clinical Teal)
| Token | Value | Contrast | Role |
|---|---|---|---|
| `--cb-accent` | `#0F766E` | 5.5:1 with `#FFFFFF`; 5.1:1 on `#F6F8F9` | Primary CTA, active nav indicator, links |
| `--cb-accent-hover` | `#115E59` | 7.6:1 with `#FFFFFF` | Primary hover state |
| `--cb-accent-active` | `#134E4A` | 9.4:1 with `#FFFFFF` | Primary pressed state |
| `--cb-accent-soft` | `#E6F4F2` | 6.8:1 with `--cb-accent-ink` | Soft teal highlight surface, active pills |
| `--cb-accent-border` | `#99D5CD` | — | Tinted border on spotlight and info containers |
| `--cb-accent-ink` | `#0F5D56` | 6.8:1 on `#E6F4F2` | Text inside soft teal containers |
| `--cb-text-on-accent` | `#FFFFFF` | 5.5:1 on `#0F766E` | Text on solid teal buttons |

### Semantic Status & Feedback
Status is always communicated with **text label + shape/dot or icon + color** (never color alone).

| Status / Role | Background | Border | Text | Contrast | Indicator |
|---|---|---|---|---|---|
| **Pending** | `#FEF3C7` | `#E8C872` | `#854D0E` | 6.2:1 | `#B45309` |
| **Confirmed** | `#E6F4F2` | `#99D5CD` | `#0F5D56` | 6.8:1 | `#0F766E` |
| **Arrived** | `#E8F3FA` | `#9BC7E3` | `#0C4A6E` | 8.5:1 | `#0369A1` |
| **In Consultation** | `#DCF2EE` | `#76C7BA` | `#0B4F4A` | 8.1:1 | `#0F766E` |
| **Completed** | `#E7F6EC` | `#A3D9B5` | `#166534` | 6.4:1 | `#15803D` |
| **Cancelled** | `#EEF2F5` | `#CBD5DE` | `#3E4E59` | 7.7:1 | `#64748B` |
| **No-Show** | `#FCECEE` | `#F0B7BE` | `#9F1239` | 7.0:1 | `#BE123C` |
| **Success Alert** | `#ECFDF5` | `#A7E3C5` | `#065F46` | 7.3:1 | `#059669` |
| **Warning Alert** | `#FFFBEB` | `#F2D58B` | `#78350F` | 8.8:1 | `#B45309` |
| **Danger Alert / Action** | `#FEF2F2` / `#B91C1C` | `#F5C2C7` | `#991B1B` / `#FFFFFF` | 7.6:1 / 6.5:1 | `#B91C1C` |
| **Info Alert** | `#EDF8F7` | `#A9DBD5` | `#115E59` | 7.0:1 | `#0F766E` |

## 3. Typography

- **Primary UI family (`--cb-font-sans`):** `"Segoe UI Variable Text", "Segoe UI", -apple-system, BlinkMacSystemFont, "Helvetica Neue", Arial, sans-serif` — clean, zero-CDN humanist system sans suited for operational healthcare software.
- **Monospace (`--cb-font-mono`):** `"Cascadia Code", "SFMono-Regular", Consolas, "Liberation Mono", Menlo, monospace` — used strictly for booking references (e.g., `CB-V7C7-VVEG`) and technical identifiers, styled in calm neutral pill surfaces rather than pink `<code>`.
- **Fixed `rem` scale** (base `16px` / `1rem` on all viewports for consistent legibility; no shrinking below `14px` on mobile):
  - `--cb-text-xs`: `0.75rem` (12px) — uppercase table headers, compact metadata
  - `--cb-text-sm`: `0.875rem` (14px) — secondary copy, badges, helper text, compact controls
  - `--cb-text-base`: `1rem` (16px) — body text, inputs, primary controls (`line-height: 1.5`)
  - `--cb-text-lg`: `1.125rem` (18px) — card titles, spotlight primary time
  - `--cb-text-xl`: `1.375rem` (22px) — section headings (`h2`), tight tracking `-0.02em`
  - `--cb-text-2xl`: `1.75rem` (28px) — page headings (`h1`), tight tracking `-0.025em`
  - `--cb-text-metric`: `1.875rem` (30px) — dashboard metric numbers (`font-variant-numeric: tabular-nums`)
- **Readability rules:** Prose measure capped at `65ch–72ch`. Tables, times, and counts always use `font-variant-numeric: tabular-nums`. Headings use `text-wrap: balance`.

## 4. Spacing Scale

4px base unit (`0.25rem`):
- `--cb-space-1`: `0.25rem` (4px) — tight inline gaps
- `--cb-space-2`: `0.5rem` (8px) — control spacing, minimum touch target separation
- `--cb-space-3`: `0.75rem` (12px) — compact card/table cell padding
- `--cb-space-4`: `1rem` (16px) — standard grid gutter, form field spacing
- `--cb-space-5`: `1.25rem` (20px) — card padding on mobile
- `--cb-space-6`: `1.5rem` (24px) — card padding on desktop, section header gap
- `--cb-space-8`: `2rem` (32px) — separation between major page sections
- `--cb-space-10`: `2.5rem` (40px) — generous vertical rhythm on auth and empty states

## 5. Border Radius

- `--cb-radius-sm`: `0.5rem` (8px) — inputs, buttons, booking reference tags, small alerts
- `--cb-radius-md`: `0.75rem` (12px) — standard cards, tables, dropdown menus, alerts
- `--cb-radius-lg`: `1rem` (16px) — spotlight cards and auth container
- `--cb-radius-pill`: `9999px` — status badges and role pills only

## 6. Shadows & Elevation

Elevation is declared once per surface (crisp 1px border **or** soft offset shadow, avoiding double-heavy ghost borders):
- `--cb-shadow-none`: `none` — flat inline containers, stat cards (relying on `--cb-border`)
- `--cb-shadow-xs`: `0 1px 2px rgba(19, 32, 38, 0.05)` — primary buttons, subtle inputs
- `--cb-shadow-sm`: `0 2px 8px -2px rgba(19, 32, 38, 0.07), 0 1px 3px rgba(19, 32, 38, 0.04)` — elevated spotlight cards, dropdown menus
- `--cb-shadow-md`: `0 10px 28px -8px rgba(19, 32, 38, 0.10), 0 2px 6px rgba(19, 32, 38, 0.04)` — centered auth card

## 7. Motion & Accessibility

- **Transitions:** Fast, calm `150ms–200ms cubic-bezier(0.2, 0, 0, 1)` on hover, focus, and active states only. No scroll-reveal choreography or page-load entrance animations on operational screens.
- **Reduced motion:** `@media (prefers-reduced-motion: reduce)` disables all transitions and animations.
- **Focus visibility:** All interactive controls use `:focus-visible` with a high-contrast dual ring (`0 0 0 2px var(--cb-bg-surface), 0 0 0 4px var(--cb-focus-ring)`).
- **Tap targets:** Minimum `44px` (`2.75rem`) height on all primary controls, form inputs, navigation links on mobile, and mobile stacked-card actions, with at least `8px` spacing between adjacent targets.
- **Browser surfaces:** `::selection`, `caret-color`, and link `text-underline-offset` are themed from `--cb-accent` tokens.

## 8. Component Rules

- **Layout Shell (`Pages/Shared/_Layout.cshtml`):** Skip-to-main-content link (`.cb-skip-link`) visible on keyboard focus, sticky clinical navbar (`cb-navbar`) with plain `ClinicBooking` wordmark, `aria-current="page"` active links, role pill badges (`Admin`, `Staff`, `Doctor`, `Patient`), single-row tablet layout (`768px`, full-width navbar container between `768px` and `991px` with decorative logout icon hidden to prevent right-edge clipping), full-width `44px` mobile menu controls, icon+text dismissible alerts (`role="status"` / `role="alert"`), and a two-sided footer showing the active clinic time zone (`ClinicClock.IanaTimeZoneId`).
- **Status Badges (`Pages/Shared/_AppointmentStatusBadge.cshtml`):** Pill shape (`--cb-radius-pill`), tinted semantic background + `1px` semantic border + `>= 6:1` dark semantic text + distinct 14px inline SVG icon + explicit status text across all seven statuses (`Pending`, `Confirmed`, `Arrived`, `In Consultation`, `Completed`, `Cancelled`, `No-Show`).
- **Staff & Doctor Calendar (`Pages/Calendar/Index.cshtml`):** Pure CSS Grid time board (`08:00–17:00`, 36 15-minute tracks positioned via static `.cb-cal-r-1..36` and `.cb-cal-s-1..36` classes with zero inline `style=` attributes), clickable open slots, icon+text unavailable blocks (breaks, leave, holidays, non-working hours), and a single-doctor chronological agenda list (`.cb-cal-mobile`) below `768px`.
- **Live Queue Board (`Pages/Queue/Index.cshtml`, `_QueueBoardContent.cshtml`):** Summary cards (`Waiting Now`, `In Consultation`, `Longest Wait`), live 20-second polling indicator bar with manual `Refresh now`, monospace queue number chips (`.cb-queue-num`), `Next in line` pills, and a Doctor `Current Patient` spotlight card (`.cb-queue-spotlight`).
- **Family Members & Waitlist (`Pages/Account/Family.cshtml`, `Pages/Waitlist/Index.cshtml`):** Dependent management cards, "Who is this for?" selector inside the booking stepper, inline `.cb-waitlist-callout` when a date is full, and icon+text waitlist status badges.
- **Admin Reports (`Pages/Reports/Index.cshtml`):** Inline SVG bar charts (appointments per day/week, status breakdown, doctor utilization) styled solely through `--cb-*` CSS classes, a CSS Grid weekday × hour heatmap with explicit numeric counts in every cell across a high-contrast 5-step clinical teal ramp (`.cb-heat-0` to `.cb-heat-4`), expandable `<details>` HTML table alternatives for every chart, empty states, and PII-free CSV export.
- **Buttons:** One unified radius (`--cb-radius-sm`), medium-semibold weight (`600`), clear visual hierarchy, and progressive submit-loading protection (`wwwroot/js/site.js` setting `aria-busy="true"` and `.is-loading` on valid POST submissions):
  - Primary (`.btn-primary`): solid `--cb-accent` teal for the single dominant action per view.
  - Secondary (`.btn-outline-secondary`): white surface with `--cb-border-strong` border and `--cb-text-primary` text.
  - Subtle Action (`.btn-outline-primary`, `.btn-outline-info`): calm teal-outline styling.
  - Destructive (`.btn-outline-danger`, `.btn-danger`): muted crimson outline for cancel/delete actions; solid crimson only on explicit destructive confirmations.
- **Inputs & Forms:** Visible labels above every field (`font-weight: 600`, `14px`), `44px` minimum height, crisp `--cb-border-strong` border, right-padded `.form-select` (`2.25rem`, suppressing duplicate native picker icon via `::picker-icon`), calm teal focus ring, inline error messages directly below the invalid field in `--cb-danger`, and structured `.cb-form-card` containers with `.cb-form-actions`.
- **Cards:** `--cb-bg-surface` on `--cb-bg-canvas` with `--cb-radius-md` (`12px`) and `1px solid var(--cb-border)`. No nested cards. Spotlight cards (e.g., Next Appointment) use `--cb-radius-lg` (`16px`) and `--cb-accent-border`. Centered auth cards (`.cb-auth-card`) declare elevation once via `--cb-shadow-md` without an outer border.
- **Doctor Directory & Profiles (`Pages/Doctors/Directory.cshtml`, `Profile.cshtml`, `MyProfile.cshtml`):** Initials avatars (`.cb-avatar`), language tags, consultation fee metadata, star rating pills (`.cb-rating-pill`, showing `New` until 3 reviews), `"Verified patient"` review cards (`.cb-review-card`), and a responsive filter bar.
- **Group Sessions, Telehealth & Packages (`Pages/GroupSessions/*`, `Pages/Appointments/Details.cshtml`, `Pages/Packages/*`):** Calendar group blocks (`.cb-cal-group`) with seat-count pills (`.cb-cal-seat-pill`), icon+text `Online` visit mode badges and meeting-link callouts, and package cards displaying remaining sessions, covered services, and expiry dates.
- **Notification Preferences (`Pages/Account/Notifications.cshtml`):** Stacked `.cb-pref-row` cards (horizontal on `>= 768px`) with `>= 44px` `.cb-pref-switch` Email/Push toggles and icon+text `.cb-pref-lock-badge` pills explaining locked essential clinic alerts.
- **Dashboards (`Pages/Index.cshtml`):** Role-specific operational hierarchy:
  - **Staff:** `Pending Booking Requests` queue and `Today's Schedule` appear first, followed by `Clinic Overview` stat cards.
  - **Admin:** Compact 4-card `Clinic overview` strip (`Pending Requests`, `Today's Schedule`, `Active Doctors`, `Patients & Staff`), followed by `Pending Booking Requests` and `Today's Schedule`.
  - **Patient:** `Next Appointment` spotlight card and primary `Book Appointment` CTA first, followed by summary cards, `More Upcoming Appointments` (when `> 1`), and `Appointment History`.
- **Step-by-Step Booking & Time-Slot Picker (`Pages/Appointments/Create.cshtml`, `Reschedule.cshtml`):** Live horizontal `.cb-stepper` progress indicator (single balanced row even at `360px`), sticky `Booking Summary` sidebar on desktop, accessible slot-loading skeleton (`.cb-slot-skeleton`, paused under `prefers-reduced-motion`), and a `48px`-tall 2-column mobile `.slot-grid`.
- **Details & Status History (`Pages/Appointments/Details.cshtml`):** Structured two-column `.cb-detail-grid` card, workflow action bar, `.cb-danger-card` decline panel, and a vertical `.cb-timeline` status history with clinic-timezone timestamps and note callouts.
- **Tables & Stacked Mobile Cards:** Clean bordered `.cb-table-card` containers on `>= 768px`, subtle tinted header row (`--cb-bg-subtle`), uppercase `12px` tracked labels, `tabular-nums`, single-line monospace booking references (`td code { white-space: nowrap; }`), and flat stacked cards below `768px` (dropping outer container borders so there are no nested cards).
- **Consistent States:** Shared `.cb-empty-state` / `.cb-empty-inline` empty states, `.cb-slot-skeleton` loading states, and centered `.cb-state-card` surfaces for `/Account/AccessDenied`, `/Error`, and unlinked `/Account/Profile`.

## 9. Verification & Skill Alignment

- **Automated checks:** `dotnet build ClinicBooking.csproj` (`0` warnings, `0` errors); `dotnet test tests/ClinicBooking.Tests/ClinicBooking.Tests.csproj` (`175/175` passing across V1–V7); static audit confirmed zero hard-coded hex colors, inline `style=` attributes, `@Html.Raw`, CDN links, or positive `tabindex` values in `Pages/**/*.cshtml`.
- **Responsive & Accessibility Pass:** Verified end-to-end across Admin, Staff, Doctor, and Patient roles at `1280x900`, `768x900`, and `360x800` with zero horizontal page scrolling, single-row `768px` navbars with zero right-edge clipping, visible keyboard `Tab` skip-to-content link, `>= 44px` mobile touch controls, table alternatives for all report charts, and `>= 4.5:1` contrast across all semantic token pairs.
- **README Screenshots:** V6 and V7 screenshots captured in `docs/screenshots/` (`doctor-directory.png`, `doctor-profile.png`, `feedback-moderation.png`, `group-session.png`, `online-visit.png`, `packages.png`, `notification-preferences.png`, plus V6 operational/mobile views) using seeded fake data only.
- **Applied from `impeccable`:** Operate-mode restraint, fixed `rem` scale, single sans family, browser-surface theming (`::selection`, `caret-color`, `tabular-nums`), elevation declared once, skeleton loading states, no eyebrow kickers, no one-sided border stripes.
- **Applied from `ui-ux-pro-max`:** Priority-ordered accessibility checks (`>= 4.5:1`, `44px` targets, visible focus, `prefers-reduced-motion`), clinical teal/neutral palette direction, inline SVG iconography without emojis.
- **Applied from `taste`:** Equal content edges, single unified button/card/radius system, clear action copy (verb + object), zero violet/lavender tints, strict 360px/768px/desktop overflow checks.
- **Rule precedence resolved:** Project rules took precedence over skill suggestions for Google Fonts CDN, unapproved font binaries, GSAP scroll-reveal choreography, and standalone marketing CSS kits. All UI runs strictly on Razor Pages, Bootstrap 5, self-hosted/system assets, inline SVGs, and `wwwroot/css/site.css` tokens.
