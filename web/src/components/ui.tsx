import type { ButtonHTMLAttributes, ReactNode } from "react";
import { cn } from "../lib/cn";

export function Button({
  variant = "default",
  size = "md",
  className,
  children,
  ...props
}: ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: "default" | "primary" | "ghost" | "danger" | "subtle";
  size?: "sm" | "md";
}) {
  return (
    <button
      type="button"
      className={cn(
        "inline-flex items-center justify-center gap-1.5 rounded-md border font-medium transition",
        "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-sky-500/60 disabled:cursor-not-allowed disabled:opacity-40",
        size === "sm" ? "h-7 px-2 text-[11.5px]" : "h-8 px-3 text-xs",
        variant === "default" && "border-slate-700 bg-slate-800/80 text-slate-100 hover:bg-slate-700/80",
        variant === "primary" && "border-sky-500/60 bg-sky-500/15 text-sky-200 hover:bg-sky-500/25",
        variant === "ghost" && "border-transparent bg-transparent text-slate-300 hover:bg-slate-800/70 hover:text-white",
        variant === "danger" && "border-rose-500/50 bg-rose-500/10 text-rose-200 hover:bg-rose-500/20",
        variant === "subtle" && "border-slate-800 bg-slate-900/60 text-slate-300 hover:bg-slate-800/80",
        className,
      )}
      {...props}
    >
      {children}
    </button>
  );
}

export function Panel({
  title,
  subtitle,
  actions,
  children,
  className,
  bodyClassName,
}: {
  title?: ReactNode;
  subtitle?: ReactNode;
  actions?: ReactNode;
  children: ReactNode;
  className?: string;
  bodyClassName?: string;
}) {
  return (
    <section className={cn("flex min-h-0 flex-col rounded-lg border border-slate-800 bg-slate-900/50", className)}>
      {(title || actions) && (
        <header className="flex shrink-0 items-center justify-between gap-2 border-b border-slate-800 px-3 py-2">
          <div className="min-w-0">
            {title && <h2 className="truncate text-[12.5px] font-semibold tracking-wide text-slate-200">{title}</h2>}
            {subtitle && <p className="truncate text-[11px] text-slate-500">{subtitle}</p>}
          </div>
          {actions && <div className="flex shrink-0 items-center gap-1.5">{actions}</div>}
        </header>
      )}
      <div className={cn("min-h-0 flex-1", bodyClassName)}>{children}</div>
    </section>
  );
}

export function Stat({ label, value, hint }: { label: string; value: ReactNode; hint?: string }) {
  return (
    <div className="rounded-md border border-slate-800 bg-slate-900/60 px-2.5 py-2">
      <div className="text-[10px] font-medium uppercase tracking-wider text-slate-500">{label}</div>
      <div className="mt-0.5 font-mono text-sm text-slate-100">{value}</div>
      {hint && <div className="mt-0.5 text-[10px] text-slate-500">{hint}</div>}
    </div>
  );
}

export function Badge({
  children,
  tone = "slate",
  className,
}: {
  children: ReactNode;
  tone?: "slate" | "amber" | "rose" | "emerald" | "sky" | "violet";
  className?: string;
}) {
  const tones: Record<string, string> = {
    slate: "border-slate-700 bg-slate-800/70 text-slate-300",
    amber: "border-amber-500/40 bg-amber-500/10 text-amber-200",
    rose: "border-rose-500/40 bg-rose-500/10 text-rose-200",
    emerald: "border-emerald-500/40 bg-emerald-500/10 text-emerald-200",
    sky: "border-sky-500/40 bg-sky-500/10 text-sky-200",
    violet: "border-violet-500/40 bg-violet-500/10 text-violet-200",
  };
  return (
    <span
      className={cn(
        "inline-flex items-center gap-1 rounded border px-1.5 py-0.5 text-[10.5px] font-medium leading-none",
        tones[tone],
        className,
      )}
    >
      {children}
    </span>
  );
}
