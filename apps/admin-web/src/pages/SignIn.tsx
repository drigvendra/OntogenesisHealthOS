import { Illustration, Logo, LogoMark } from "@healthos/ui-kit";
import { Blocks, Fingerprint, LockKeyhole, ScrollText } from "lucide-react";

const points = [
  { icon: <LockKeyhole />, title: "Isolated by design", text: "Every organization's data is separated inside the database itself, not just in the screens." },
  { icon: <Fingerprint />, title: "Multi-factor sign-in", text: "Administrative actions require a second factor; sensitive access is time-boxed and approved." },
  { icon: <ScrollText />, title: "Tamper-evident audit", text: "Each change is recorded in a hash-chained audit trail you can verify at any time." },
  { icon: <Blocks />, title: "Modular products", text: "Quality, clinic, specialty and equipment modules: switch on only what you license." },
];

export function SignInPage({ loginHref }: { loginHref: string }) {
  return (
    <div className="grid min-h-screen bg-surface font-sans text-text lg:grid-cols-2">
      <section className="relative hidden overflow-hidden bg-sidebar p-12 text-white lg:flex lg:flex-col lg:justify-between" aria-label="About HealthOS">
        <Logo product="HealthOS" />
        <div className="relative z-10 max-w-md">
          <h2 className="text-3xl font-semibold leading-tight tracking-tight">One secure platform for quality, clinics and care operations.</h2>
          <ul className="mt-10 space-y-6">
            {points.map((p) => (
              <li key={p.title} className="flex gap-4">
                <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-white/10 [&>svg]:h-5 [&>svg]:w-5" aria-hidden="true">{p.icon}</span>
                <span>
                  <span className="block font-medium">{p.title}</span>
                  <span className="block text-sm text-sidebar-text">{p.text}</span>
                </span>
              </li>
            ))}
          </ul>
        </div>
        <p className="relative z-10 text-xs text-sidebar-muted">© Ontogenesis Technologies · development environment with synthetic data only</p>
        {/* Decorative background: concentric "cell" rings */}
        <svg className="pointer-events-none absolute -right-32 -top-32 h-[36rem] w-[36rem] opacity-20" viewBox="0 0 200 200" aria-hidden="true">
          {[90, 70, 50, 30].map((r) => <circle key={r} cx="100" cy="100" r={r} fill="none" stroke="currentColor" strokeWidth="0.6" />)}
          <circle cx="130" cy="75" r="8" fill="currentColor" />
        </svg>
      </section>

      <main className="flex items-center justify-center p-8">
        <div className="w-full max-w-sm">
          <div className="mb-8 lg:hidden"><Logo product="HealthOS" tone="dark" /></div>
          <Illustration name="clinic" className="mb-4 h-32 w-48" />
          <LogoMark size={40} className="mb-4 hidden lg:block" />
          <h1 className="text-2xl font-semibold tracking-tight">Sign in</h1>
          <p className="mb-8 mt-2 text-text-muted">Use your organization account to continue.</p>
          <a
            href={loginHref}
            className="flex w-full items-center justify-center rounded-lg bg-brand-600 px-4 py-2.5 text-sm font-medium text-white shadow-sm hover:bg-brand-800 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
          >
            Sign in
          </a>
          <p className="mt-6 text-xs text-text-muted">
            You will be redirected to your organization's identity provider. HealthOS never sees your password.
          </p>
        </div>
      </main>
    </div>
  );
}
