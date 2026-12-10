import { Illustration, Logo, LogoMark, type IllustrationName } from "@healthos/ui-kit";
import { CalendarCheck, Fingerprint, IndianRupee, LockKeyhole, ScrollText, Stethoscope } from "lucide-react";

const points = [
  { icon: <CalendarCheck />, title: "Appointments and online booking", text: "A calendar for every doctor; patients request times from their phone and you confirm." },
  { icon: <Stethoscope />, title: "Records, charts and prescriptions", text: "Signed notes, dental and eye charts, prescriptions and photos in one patient record." },
  { icon: <IndianRupee />, title: "GST invoices, UPI and day close", text: "Bills, receipts, dues and the owner's dashboard, with exports for your accountant." },
  { icon: <LockKeyhole />, title: "Each clinic's data kept apart", text: "Separated inside the database itself, with multi-factor sign-in and a tamper-evident audit trail." },
];

const scenes: { name: IllustrationName; label: string; className: string }[] = [
  { name: "tooth", label: "Dental", className: "left-0 top-0 -rotate-3" },
  { name: "eye", label: "Eye care", className: "right-0 top-6 rotate-2" },
  { name: "calendar", label: "Booking", className: "left-8 bottom-0 rotate-1" },
  { name: "billing", label: "Billing", className: "right-6 bottom-4 -rotate-2" },
];

export function SignInPage({ loginHref }: { loginHref: string }) {
  return (
    <div className="grid min-h-screen bg-surface font-sans text-text lg:grid-cols-[1.15fr_1fr]">
      <section className="relative hidden overflow-hidden bg-gradient-to-br from-sidebar via-brand-800 to-brand-600 p-12 text-white lg:flex lg:flex-col lg:justify-between" aria-label="About HealthOS">
        <Logo product="HealthOS" />
        <div className="relative z-10 grid max-w-2xl gap-10 xl:grid-cols-[1fr_15rem] xl:items-center">
          <div>
            <p className="text-sm font-medium uppercase tracking-widest text-white/70">For dental, eye care and general clinics</p>
            <h2 className="mt-2 text-3xl font-semibold leading-tight tracking-tight xl:text-4xl">Run your whole clinic from one place.</h2>
            <ul className="mt-8 space-y-5">
              {points.map((p) => (
                <li key={p.title} className="flex gap-4">
                  <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-xl bg-white/15 ring-1 ring-white/20 [&>svg]:h-5 [&>svg]:w-5" aria-hidden="true">{p.icon}</span>
                  <span>
                    <span className="block font-medium">{p.title}</span>
                    <span className="block text-sm text-white/75">{p.text}</span>
                  </span>
                </li>
              ))}
            </ul>
          </div>
          <div className="relative hidden h-72 xl:block" aria-hidden="true">
            {scenes.map((s) => (
              <figure key={s.name} className={`absolute w-36 rounded-2xl bg-white/95 p-2 text-center text-xs font-semibold text-slate-700 shadow-2xl ${s.className}`}>
                <Illustration name={s.name} className="h-20 w-full" />
                <figcaption className="mt-1">{s.label}</figcaption>
              </figure>
            ))}
          </div>
        </div>
        <div className="relative z-10 flex flex-wrap items-center gap-x-6 gap-y-2 text-xs text-white/70">
          <span className="inline-flex items-center gap-1.5"><Fingerprint className="h-4 w-4" aria-hidden="true" />Multi-factor sign-in</span>
          <span className="inline-flex items-center gap-1.5"><ScrollText className="h-4 w-4" aria-hidden="true" />Every change audited</span>
          <span>© Ontogenesis Technologies · development environment with synthetic data only</span>
        </div>
        <svg className="pointer-events-none absolute -right-32 -top-32 h-[36rem] w-[36rem] opacity-20" viewBox="0 0 200 200" aria-hidden="true">
          {[90, 70, 50, 30].map((r) => <circle key={r} cx="100" cy="100" r={r} fill="none" stroke="currentColor" strokeWidth="0.6" />)}
          <circle cx="130" cy="75" r="8" fill="currentColor" />
        </svg>
      </section>

      <main className="flex items-center justify-center p-8">
        <div className="w-full max-w-sm">
          <div className="mb-8 lg:hidden"><Logo product="HealthOS" tone="dark" /></div>
          <Illustration name="welcome" className="mb-4 h-36 w-52" />
          <LogoMark size={40} className="mb-4 hidden lg:block" />
          <h1 className="text-2xl font-semibold tracking-tight">Welcome back</h1>
          <p className="mb-8 mt-2 text-text-muted">Sign in with your clinic account to see today's patients, bookings and collections.</p>
          <a
            href={loginHref}
            className="flex w-full items-center justify-center rounded-lg bg-brand-600 px-4 py-3 text-sm font-semibold text-white shadow-md transition hover:bg-brand-800 hover:shadow-lg focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
          >
            Sign in
          </a>
          <p className="mt-6 text-xs text-text-muted">
            You will be taken to your organization's secure sign-in page. HealthOS never sees your password.
          </p>
        </div>
      </main>
    </div>
  );
}
