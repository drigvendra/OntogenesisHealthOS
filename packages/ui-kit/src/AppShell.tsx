import { Menu, X } from "lucide-react";
import { useState, type ReactNode } from "react";
import { Logo } from "./Logo";
import { toneSolid, type Tone } from "./Tone";

export interface NavItem {
  label: string;
  href: string;
  icon?: ReactNode;
  current?: boolean;
  /** Area colour of the item's icon tile. */
  tone?: Tone;
}

export interface NavSection {
  title?: string;
  items: NavItem[];
}

/**
 * Application frame: brand sidebar with grouped navigation (collapsible on small screens), top bar,
 * and main content. `renderLink` plugs in the app's router Link so navigation stays client-side.
 */
export function AppShell({
  productName,
  sections,
  topBar,
  children,
  renderLink,
  footer,
  brand,
  search,
}: {
  productName: string;
  /** Replaces the product logo at the top of the sidebar (e.g. the organization's own logo and name). */
  brand?: ReactNode;
  /** Shown at the left of the top bar (e.g. a global search box). */
  search?: ReactNode;
  sections: NavSection[];
  topBar?: ReactNode;
  children: ReactNode;
  renderLink?: (item: NavItem, className: string, content: ReactNode) => ReactNode;
  footer?: ReactNode;
}) {
  const [open, setOpen] = useState(false);
  const linkClass =
    "flex items-center gap-3 rounded-lg px-2.5 py-1.5 text-sm text-sidebar-text transition-colors hover:bg-sidebar-active hover:text-white " +
    "aria-[current=page]:bg-sidebar-active aria-[current=page]:font-medium aria-[current=page]:text-white " +
    "focus-visible:outline-2 focus-visible:outline-brand-500";

  const nav = (
    <nav aria-label="Main" className="flex-1 space-y-6 overflow-y-auto px-3 py-4">
      {sections.filter((s) => s.items.length > 0).map((section, i) => (
        <div key={section.title ?? i}>
          {section.title ? <p className="mb-2 px-3 text-[11px] font-semibold uppercase tracking-wider text-sidebar-muted">{section.title}</p> : null}
          <ul className="space-y-1">
            {section.items.map((item) => {
              const content = (
                <>
                  {item.tone
                    ? <span className={`flex h-6 w-6 shrink-0 items-center justify-center rounded-md text-white ${toneSolid[item.tone]} [&>svg]:h-3.5 [&>svg]:w-3.5`} aria-hidden="true">{item.icon}</span>
                    : <span className="h-4 w-4 shrink-0 [&>svg]:h-4 [&>svg]:w-4" aria-hidden="true">{item.icon}</span>}
                  <span>{item.label}</span>
                </>
              );
              return (
                <li key={item.href} onClick={() => setOpen(false)}>
                  {renderLink ? (
                    renderLink(item, linkClass, content)
                  ) : (
                    <a href={item.href} aria-current={item.current ? "page" : undefined} className={linkClass}>{content}</a>
                  )}
                </li>
              );
            })}
          </ul>
        </div>
      ))}
    </nav>
  );

  return (
    <div className="flex min-h-screen bg-surface font-sans text-text">
      <a href="#main" className="sr-only focus:not-sr-only focus:absolute focus:z-50 focus:bg-surface-raised focus:p-2">
        Skip to main content
      </a>

      <aside aria-label="Sidebar" className="hidden w-64 shrink-0 flex-col bg-sidebar md:flex">
        <div className="border-b border-white/10 px-5 py-5">{brand ?? <Logo product={productName} />}</div>
        {nav}
        {footer ? <div className="border-t border-white/10 px-5 py-4 text-xs text-sidebar-muted">{footer}</div> : null}
      </aside>

      {open ? (
        <div className="fixed inset-0 z-40 md:hidden">
          <div className="absolute inset-0 bg-black/40" onClick={() => setOpen(false)} />
          {/* Tapping a page in the menu opens it and closes the menu. */}
          <aside aria-label="Mobile sidebar" className="absolute inset-y-0 left-0 flex w-[min(18rem,85vw)] flex-col overflow-y-auto bg-sidebar shadow-2xl"
            onClick={(e) => { if ((e.target as HTMLElement).closest("a")) setOpen(false); }}
            onKeyDown={(e) => { if (e.key === "Escape") setOpen(false); }}>
            <div className="flex items-center justify-between px-5 py-5">
              {brand ?? <Logo product={productName} />}
              <button type="button" className="rounded p-1 text-sidebar-text" aria-label="Close menu" onClick={() => setOpen(false)}><X className="h-5 w-5" /></button>
            </div>
            {nav}
            {footer ? <div className="border-t border-white/10 px-5 py-4 text-xs text-sidebar-muted">{footer}</div> : null}
          </aside>
        </div>
      ) : null}

      <div className="flex min-w-0 flex-1 flex-col overflow-x-clip">
        {/* Phones: menu button and actions on the first row, search full width underneath. Tablets and up: one row. */}
        <header className="sticky top-0 z-30 flex min-h-16 flex-wrap items-center gap-x-3 gap-y-2 border-b border-border bg-surface-raised/90 px-3 py-2 backdrop-blur sm:px-4 md:flex-nowrap md:px-8 md:py-0">
          <button type="button" className="rounded p-2 md:hidden" aria-label="Open menu" onClick={() => setOpen(true)}><Menu className="h-5 w-5" /></button>
          {search ? <div className="order-last w-full md:order-none md:w-auto md:min-w-[12rem] md:flex-1">{search}</div> : <div className="flex-1" />}
          <div className="ml-auto flex min-w-0 shrink items-center justify-end gap-1 sm:gap-2">{topBar}</div>
        </header>
        <main id="main" className="mx-auto w-full max-w-[1400px] flex-1 px-4 py-6 md:px-8 md:py-8">
          {children}
        </main>
      </div>
    </div>
  );
}
