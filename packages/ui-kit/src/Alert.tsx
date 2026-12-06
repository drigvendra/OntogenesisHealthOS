import { AlertTriangle, CheckCircle2, Info, XCircle } from "lucide-react";
import type { ReactNode } from "react";

type Tone = "danger" | "warning" | "info" | "success";

const tones: Record<Tone, { box: string; icon: ReactNode }> = {
  danger: { box: "bg-danger-50 border-danger-600", icon: <XCircle className="h-5 w-5 text-danger-600" /> },
  warning: { box: "bg-warning-50 border-warning-700", icon: <AlertTriangle className="h-5 w-5 text-warning-700" /> },
  info: { box: "bg-brand-50 border-brand-600", icon: <Info className="h-5 w-5 text-brand-700" /> },
  success: { box: "bg-success-50 border-success-600", icon: <CheckCircle2 className="h-5 w-5 text-success-600" /> },
};

export function Alert({ tone = "info", title, children }: { tone?: Tone; title: string; children?: ReactNode }) {
  return (
    <div role={tone === "danger" ? "alert" : "status"} className={`flex gap-3 rounded-xl border-l-4 p-4 ${tones[tone].box}`}>
      <span className="mt-0.5 shrink-0" aria-hidden="true">{tones[tone].icon}</span>
      <div>
        <p className="font-semibold text-text">{title}</p>
        {children ? <div className="mt-1 text-sm text-text-muted">{children}</div> : null}
      </div>
    </div>
  );
}
