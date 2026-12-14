import { useEffect, useState } from 'react';
import {
  type FacultyRecord,
  type SecurityIncidentRecord,
  type StudentSessionRecord,
} from '../data/mockData';
import { formatDurationLong } from '../lib/totp';
import {
  IconCamera,
  IconCheck,
  IconClose,
  IconCopy,
  IconLock,
  IconPowerExit,
  IconShieldAlert,
} from './Icons';

/* ── 1. Student Session Inspector & Live Rotating 6-Digit PIN Drawer ─────────────── */

interface SessionDrawerProps {
  session: StudentSessionRecord | null;
  totp?: { code: string; formatted: string; secondsRemaining: number };
  nowMs: number;
  isSuperAdmin: boolean;
  faculties: FacultyRecord[];
  onClose: () => void;
  onRemoteExit: (session: StudentSessionRecord) => void;
  onToggleFreeze: (session: StudentSessionRecord) => void;
  onReassignFaculty: (sessionId: string, facultyEmail: string) => void;
}

export function SessionInspectorDrawer({
  session,
  totp,
  nowMs,
  isSuperAdmin,
  faculties,
  onClose,
  onRemoteExit,
  onToggleFreeze,
  onReassignFaculty,
}: SessionDrawerProps) {
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && session) onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [session, onClose]);

  if (!session) return null;

  const progressRatio = (totp?.secondsRemaining ?? 30) / 30;
  const circumference = 2 * Math.PI * 18;
  const strokeDashoffset = circumference * (1 - progressRatio);

  const handleCopy = async () => {
    if (!totp) return;
    try {
      await navigator.clipboard.writeText(totp.code);
      setCopied(true);
      setTimeout(() => setCopied(false), 1800);
    } catch {
      // Clipboard fallback ignored
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex justify-end bg-black/55" onClick={onClose}>
      <aside
        role="dialog"
        aria-modal="true"
        aria-label={`Session details for ${session.studentName}`}
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-[440px] h-full overflow-y-auto p-6 flex flex-col justify-between overscroll-contain"
        style={{
          backgroundColor: 'var(--bg-raised)',
          borderLeft: '1px solid var(--border-strong)',
          boxShadow: 'var(--shadow-floating)',
        }}
      >
        <div>
          <div className="flex items-start justify-between gap-3 pb-4" style={{ borderBottom: '1px solid var(--border-default)' }}>
            <div>
              <div className="text-label-caps mb-1" style={{ color: 'var(--text-tertiary)' }}>
                Workstation Session
              </div>
              <h2 className="text-heading-page" style={{ color: 'var(--text-primary)' }}>
                {session.studentName}
              </h2>
              <div className="text-body-regular" style={{ color: 'var(--text-secondary)' }}>
                {session.studentEmail}
              </div>
            </div>
            <button
              type="button"
              onClick={onClose}
              aria-label="Close session details"
              className="btn-transition p-2 rounded-[8px]"
              style={{
                backgroundColor: 'var(--bg-field-canvas)',
                color: 'var(--icon-default)',
              }}
            >
              <IconClose size={16} />
            </button>
          </div>

          {/* Live Google-Authenticator Style Rotating 6-Digit Exit PIN */}
          <div
            className="mt-5 rounded-[12px] p-4"
            style={{
              backgroundColor: 'var(--bg-canvas)',
              border: '1px solid var(--border-strong)',
            }}
          >
            <div className="flex items-center justify-between mb-2">
              <span className="text-label-caps" style={{ color: 'var(--text-tertiary)' }}>
                Dynamic 6-Digit Exit PIN (TOTP)
              </span>
              <span className="text-body-small tabular-nums" style={{ color: 'var(--text-secondary)' }}>
                Rotates in {totp?.secondsRemaining ?? 30}s
              </span>
            </div>

            <div className="flex items-center justify-between gap-3">
              <div className="flex items-center gap-3.5">
                <svg width="44" height="44" viewBox="0 0 44 44" aria-hidden="true">
                  <circle
                    cx="22"
                    cy="22"
                    r="18"
                    fill="none"
                    stroke="var(--border-default)"
                    strokeWidth="3.5"
                  />
                  <circle
                    cx="22"
                    cy="22"
                    r="18"
                    fill="none"
                    stroke={
                      (totp?.secondsRemaining ?? 30) <= 6
                        ? 'var(--status-warn-fg)'
                        : 'var(--bg-primary)'
                    }
                    strokeWidth="3.5"
                    strokeDasharray={circumference}
                    strokeDashoffset={strokeDashoffset}
                    strokeLinecap="round"
                    transform="rotate(-90 22 22)"
                  />
                </svg>
                <div
                  className="text-[28px] leading-[34px] font-semibold tracking-[2px] tabular-nums"
                  style={{ color: 'var(--text-primary)' }}
                >
                  {session.status === 'EXITED' ? 'EXITED' : totp?.formatted ?? '--- ---'}
                </div>
              </div>

              {session.status !== 'EXITED' && (
                <button
                  type="button"
                  onClick={handleCopy}
                  className="btn-transition h-9 px-3 rounded-[8px] inline-flex items-center gap-1.5 text-body-small font-medium"
                  style={{
                    backgroundColor: 'var(--bg-field-canvas)',
                    color: 'var(--text-primary)',
                    border: '1px solid var(--border-default)',
                  }}
                >
                  {copied ? <IconCheck size={14} /> : <IconCopy size={14} />}
                  <span>{copied ? 'Copied' : 'Copy'}</span>
                </button>
              )}
            </div>

            <p className="text-body-small mt-2.5" style={{ color: 'var(--text-tertiary)' }}>
              Works 100% offline inside Klyro’s Exit PIN modal on {session.machineName}.
            </p>
          </div>

          {/* System & Active Telemetry */}
          <dl className="mt-5 grid grid-cols-2 gap-3 text-body-small">
            {[
              { label: 'Computer Name', value: session.machineName },
              { label: 'Windows Account', value: session.windowsUser },
              {
                label: 'Live Active Time',
                value:
                  session.status === 'EXITED'
                    ? 'Session Ended'
                    : formatDurationLong(session.startedAtMs, nowMs),
              },
              { label: 'Signed In At', value: session.signedInLabel },
              {
                label: 'Network Health',
                value: `${session.networkState} (${session.wifiSignal}%)`,
              },
              { label: 'Assessment', value: session.examTitle },
            ].map((item) => (
              <div
                key={item.label}
                className="rounded-[10px] p-3"
                style={{
                  backgroundColor: 'var(--bg-canvas)',
                  border: '1px solid var(--border-default)',
                }}
              >
                <dt style={{ color: 'var(--text-tertiary)' }}>{item.label}</dt>
                <dd
                  className="mt-0.5 text-body-medium tabular-nums truncate"
                  style={{ color: 'var(--text-primary)' }}
                >
                  {item.value}
                </dd>
              </div>
            ))}
          </dl>

          {/* Super Admin: Reassign Faculty */}
          {isSuperAdmin && (
            <div className="mt-5">
              <label
                htmlFor="reassign-faculty-select"
                className="block text-body-small font-medium mb-1.5"
                style={{ color: 'var(--text-secondary)' }}
              >
                Assigned Invigilator (Super Admin Only)
              </label>
              <select
                id="reassign-faculty-select"
                value={session.assignedFacultyEmail}
                onChange={(e) => onReassignFaculty(session.sessionId, e.target.value)}
                className="w-full h-10 px-3 rounded-[10px] text-body-regular"
                style={{
                  backgroundColor: 'var(--bg-canvas)',
                  color: 'var(--text-primary)',
                  border: '1px solid var(--border-strong)',
                }}
              >
                <option value="UNASSIGNED">Unassigned</option>
                {faculties.map((f) => (
                  <option key={f.email} value={f.email}>
                    {f.name} ({f.email})
                  </option>
                ))}
              </select>
            </div>
          )}
        </div>

        {/* Remote Actions Footer */}
        {session.status !== 'EXITED' && (
          <div
            className="pt-5 mt-6 flex flex-col gap-2.5"
            style={{ borderTop: '1px solid var(--border-default)' }}
          >
            <button
              type="button"
              onClick={() => onToggleFreeze(session)}
              className="btn-transition w-full h-10 rounded-[10px] inline-flex items-center justify-center gap-2 text-body-medium font-medium"
              style={{
                backgroundColor: 'var(--bg-field-canvas)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            >
              <IconLock size={16} />
              <span>{session.isFrozen ? 'Unfreeze Student Screen' : 'Freeze Student Screen'}</span>
            </button>

            <button
              type="button"
              onClick={() => onRemoteExit(session)}
              className="btn-transition w-full h-10 rounded-[10px] inline-flex items-center justify-center gap-2 text-body-medium font-medium"
              style={{
                backgroundColor: 'var(--status-danger-bg)',
                color: 'var(--status-danger-fg)',
                border: '1px solid currentColor',
              }}
            >
              <IconPowerExit size={16} />
              <span>Remote Exit Browser</span>
            </button>
          </div>
        )}
      </aside>
    </div>
  );
}

/* ── 2. Remote Exit Prompt Modal (Simulates 5s Student Countdown) ──────────────── */

interface RemoteExitModalProps {
  targets: StudentSessionRecord[];
  onClose: () => void;
  onConfirmExit: (targets: StudentSessionRecord[]) => void;
}

export function RemoteExitModal({
  targets,
  onClose,
  onConfirmExit,
}: RemoteExitModalProps) {
  const [countdown, setCountdown] = useState<number | null>(null);

  useEffect(() => {
    if (countdown === null) return;
    if (countdown <= 0) {
      onConfirmExit(targets);
      setCountdown(null);
      return;
    }
    const timer = setTimeout(() => setCountdown((c) => (c !== null ? c - 1 : null)), 1000);
    return () => clearTimeout(timer);
  }, [countdown, targets, onConfirmExit]);

  if (targets.length === 0) return null;

  const isBulk = targets.length > 1;
  const first = targets[0];

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/60" onClick={onClose}>
      <div
        role="dialog"
        aria-modal="true"
        aria-label="Confirm remote browser exit"
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-[440px] rounded-[14px] p-6"
        style={{
          backgroundColor: 'var(--bg-raised)',
          border: '1px solid var(--border-strong)',
          boxShadow: 'var(--shadow-floating)',
        }}
      >
        <div className="flex items-center gap-3 mb-3">
          <div
            className="w-10 h-10 rounded-[10px] flex items-center justify-center shrink-0"
            style={{
              backgroundColor: 'var(--status-danger-bg)',
              color: 'var(--status-danger-fg)',
            }}
          >
            <IconPowerExit size={18} />
          </div>
          <div>
            <h2 className="text-heading-brand" style={{ color: 'var(--text-primary)' }}>
              {isBulk
                ? `Remote Exit ${targets.length} Browser Sessions?`
                : `Remote Exit ${first.studentName}?`}
            </h2>
            <p className="text-body-small" style={{ color: 'var(--text-secondary)' }}>
              {isBulk
                ? 'All selected students will see a 5-second non-cancellable exit prompt.'
                : `${first.machineName} (${first.windowsUser}) · ${first.studentEmail}`}
            </p>
          </div>
        </div>

        {countdown !== null ? (
          <div
            className="my-4 rounded-[10px] p-4 text-center"
            style={{
              backgroundColor: 'var(--bg-canvas)',
              border: '1px solid var(--status-danger-fg)',
            }}
          >
            <div className="text-label-caps mb-1" style={{ color: 'var(--status-danger-fg)' }}>
              Command Sent via RTDB Stream
            </div>
            <div className="text-kpi-value tabular-nums" style={{ color: 'var(--text-primary)' }}>
              Exiting in {countdown}s…
            </div>
            <p className="text-body-small mt-1" style={{ color: 'var(--text-secondary)' }}>
              Klyro is restoring keyboard/touchpad locks and closing cleanly.
            </p>
          </div>
        ) : (
          <p className="text-body-regular my-4" style={{ color: 'var(--text-secondary)' }}>
            Klyro will display a non-cancellable exit notice on the student’s browser, flush the
            final audit record, and close the lockdown shell immediately—no physical PIN entry
            needed.
          </p>
        )}

        <div className="flex justify-end gap-2.5 mt-5">
          <button
            type="button"
            disabled={countdown !== null}
            onClick={onClose}
            className="btn-transition h-9 px-4 rounded-[10px] text-body-regular font-medium disabled:opacity-45"
            style={{
              backgroundColor: 'var(--bg-field-canvas)',
              color: 'var(--text-secondary)',
            }}
          >
            Cancel
          </button>
          <button
            type="button"
            disabled={countdown !== null}
            onClick={() => setCountdown(3)}
            className="btn-transition h-9 px-4 rounded-[10px] text-body-regular font-medium disabled:opacity-50"
            style={{
              backgroundColor: 'var(--status-danger-fg)',
              color: '#FFFFFF',
            }}
          >
            {countdown !== null ? 'Executing Exit…' : 'Confirm Remote Exit'}
          </button>
        </div>
      </div>
    </div>
  );
}

/* ── 3. Security Violation Screenshot Evidence Drawer ─────────────────────────── */

interface EvidenceDrawerProps {
  incident: SecurityIncidentRecord | null;
  onClose: () => void;
  onAuthorizeRecheck: (incident: SecurityIncidentRecord) => void;
  onRemoteExitFromIncident: (incident: SecurityIncidentRecord) => void;
}

export function EvidenceDrawer({
  incident,
  onClose,
  onAuthorizeRecheck,
  onRemoteExitFromIncident,
}: EvidenceDrawerProps) {
  if (!incident) return null;

  return (
    <div className="fixed inset-0 z-50 flex justify-end bg-black/60" onClick={onClose}>
      <aside
        role="dialog"
        aria-modal="true"
        aria-label={`Security evidence ${incident.incidentId}`}
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-[520px] h-full overflow-y-auto p-6 flex flex-col justify-between overscroll-contain"
        style={{
          backgroundColor: 'var(--bg-raised)',
          borderLeft: '1px solid var(--border-strong)',
          boxShadow: 'var(--shadow-floating)',
        }}
      >
        <div>
          <div className="flex items-start justify-between gap-3 pb-4" style={{ borderBottom: '1px solid var(--border-default)' }}>
            <div>
              <div className="text-label-caps mb-1" style={{ color: 'var(--status-danger-fg)' }}>
                Firestore Evidence Snapshot · {incident.incidentId}
              </div>
              <h2 className="text-heading-page" style={{ color: 'var(--text-primary)' }}>
                {incident.studentName}
              </h2>
              <div className="text-body-small" style={{ color: 'var(--text-secondary)' }}>
                {incident.machineName} ({incident.windowsUser}) · {incident.studentEmail}
              </div>
            </div>
            <button
              type="button"
              onClick={onClose}
              aria-label="Close evidence drawer"
              className="btn-transition p-2 rounded-[8px]"
              style={{
                backgroundColor: 'var(--bg-field-canvas)',
                color: 'var(--icon-default)',
              }}
            >
              <IconClose size={16} />
            </button>
          </div>

          {/* Simulated Auto-Captured Desktop JPEG Snapshot */}
          <div className="mt-5">
            <div className="flex items-center justify-between mb-2 text-body-small">
              <span className="inline-flex items-center gap-1.5 font-medium" style={{ color: 'var(--text-primary)' }}>
                <IconCamera size={14} />
                <span>Auto-Captured Desktop Frame</span>
              </span>
              <span className="tabular-nums" style={{ color: 'var(--text-tertiary)' }}>
                {incident.snapshotWidth}×{incident.snapshotHeight} JPEG · {incident.snapshotSizeKb} KB
              </span>
            </div>

            <div
              className="rounded-[12px] overflow-hidden relative aspect-video flex flex-col justify-between p-4"
              style={{
                background: 'linear-gradient(135deg, #0b0f17 0%, #162033 100%)',
                border: '1px solid var(--border-strong)',
              }}
            >
              <div className="flex items-center justify-between text-[11px] text-slate-400">
                <span>Klyro Kiosk Shell · {incident.machineName}</span>
                <span>Captured {incident.capturedAtLabel}</span>
              </div>

              <div className="mx-auto my-auto max-w-[340px] rounded-[10px] bg-[#1e1014]/95 border border-red-500/60 p-3.5 text-center shadow-lg">
                <div className="text-[11px] font-semibold uppercase tracking-wider text-red-400 mb-1">
                  {incident.category} Detected
                </div>
                <div className="text-[13px] font-medium text-white">
                  {incident.processName}
                </div>
                <div className="text-[11px] text-slate-300 mt-1">
                  ExamWebView automatically concealed at detection time.
                </div>
              </div>

              <div className="mx-auto px-3 py-1 rounded-full bg-amber-500/20 border border-amber-400/50 text-[11px] text-amber-200">
                Simulated desktop frame — Firestore doc: incidentSnapshots/{incident.incidentId}
              </div>
            </div>
          </div>

          <div
            className="mt-4 rounded-[10px] p-3.5 text-body-small"
            style={{
              backgroundColor: 'var(--bg-canvas)',
              border: '1px solid var(--border-default)',
              color: 'var(--text-secondary)',
            }}
          >
            <div className="font-medium mb-1" style={{ color: 'var(--text-primary)' }}>
              Watchdog Detection Details
            </div>
            <p>{incident.details}</p>
          </div>
        </div>

        <div
          className="pt-5 mt-6 flex flex-col sm:flex-row gap-2.5"
          style={{ borderTop: '1px solid var(--border-default)' }}
        >
          <button
            type="button"
            onClick={() => onAuthorizeRecheck(incident)}
            disabled={incident.reviewStatus !== 'PENDING_REVIEW'}
            className="btn-transition flex-1 h-10 rounded-[10px] inline-flex items-center justify-center gap-2 text-body-medium font-medium disabled:opacity-45"
            style={{
              backgroundColor: 'var(--status-success-bg)',
              color: 'var(--status-success-fg)',
              border: '1px solid currentColor',
            }}
          >
            <IconShieldAlert size={16} />
            <span>
              {incident.reviewStatus === 'PENDING_REVIEW'
                ? 'Authorize Environment Recheck'
                : 'Recheck Authorized'}
            </span>
          </button>

          <button
            type="button"
            onClick={() => onRemoteExitFromIncident(incident)}
            className="btn-transition h-10 px-4 rounded-[10px] inline-flex items-center justify-center gap-2 text-body-medium font-medium"
            style={{
              backgroundColor: 'var(--status-danger-bg)',
              color: 'var(--status-danger-fg)',
            }}
          >
            <IconPowerExit size={16} />
            <span>Exit Browser</span>
          </button>
        </div>
      </aside>
    </div>
  );
}

/* ── 4. Super Admin: Add Faculty / Assign Student / CSV Import Modals ────────── */

interface AddFacultyModalProps {
  open: boolean;
  onClose: () => void;
  onAdd: (name: string, email: string, department: string) => void;
}

export function AddFacultyModal({ open, onClose, onAdd }: AddFacultyModalProps) {
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [department, setDepartment] = useState('');

  if (!open) return null;

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (!name.trim() || !email.trim()) return;
    onAdd(name.trim(), email.trim().toLowerCase(), department.trim() || 'Assessment Lab');
    setName('');
    setEmail('');
    setDepartment('');
    onClose();
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/60" onClick={onClose}>
      <form
        onSubmit={handleSubmit}
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-[420px] rounded-[14px] p-6"
        style={{
          backgroundColor: 'var(--bg-raised)',
          border: '1px solid var(--border-strong)',
          boxShadow: 'var(--shadow-floating)',
        }}
      >
        <h2 className="text-heading-brand mb-1" style={{ color: 'var(--text-primary)' }}>
          Add Invigilator Faculty
        </h2>
        <p className="text-body-small mb-4" style={{ color: 'var(--text-secondary)' }}>
          Grant Google Sign-In access to a faculty Gmail ID. You can toggle access on/off anytime.
        </p>

        <div className="space-y-3">
          <div>
            <label htmlFor="fac-name" className="block text-body-small mb-1" style={{ color: 'var(--text-secondary)' }}>
              Faculty Name
            </label>
            <input
              id="fac-name"
              type="text"
              required
              value={name}
              onChange={(e) => setName(e.target.value)}
              placeholder="Prof. Karthik Rao…"
              className="w-full h-10 px-3 rounded-[10px] text-body-regular"
              style={{
                backgroundColor: 'var(--bg-canvas)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            />
          </div>
          <div>
            <label htmlFor="fac-email" className="block text-body-small mb-1" style={{ color: 'var(--text-secondary)' }}>
              Google / Gmail ID
            </label>
            <input
              id="fac-email"
              type="email"
              required
              spellCheck={false}
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              placeholder="faculty@klu.edu…"
              className="w-full h-10 px-3 rounded-[10px] text-body-regular"
              style={{
                backgroundColor: 'var(--bg-canvas)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            />
          </div>
          <div>
            <label htmlFor="fac-dept" className="block text-body-small mb-1" style={{ color: 'var(--text-secondary)' }}>
              Assigned Hall / Department
            </label>
            <input
              id="fac-dept"
              type="text"
              value={department}
              onChange={(e) => setDepartment(e.target.value)}
              placeholder="CSE Lab C (Block B-302)…"
              className="w-full h-10 px-3 rounded-[10px] text-body-regular"
              style={{
                backgroundColor: 'var(--bg-canvas)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            />
          </div>
        </div>

        <div className="flex justify-end gap-2 mt-5">
          <button
            type="button"
            onClick={onClose}
            className="btn-transition h-9 px-4 rounded-[10px] text-body-regular"
            style={{
              backgroundColor: 'var(--bg-field-canvas)',
              color: 'var(--text-secondary)',
            }}
          >
            Cancel
          </button>
          <button
            type="submit"
            className="btn-transition h-9 px-4 rounded-[10px] text-body-regular font-medium"
            style={{
              backgroundColor: 'var(--bg-primary)',
              color: 'var(--text-on-primary)',
            }}
          >
            Add Faculty
          </button>
        </div>
      </form>
    </div>
  );
}

interface AssignStudentModalProps {
  open: boolean;
  faculties: FacultyRecord[];
  defaultFacultyEmail?: string | null;
  onClose: () => void;
  onAssign: (studentName: string, studentEmail: string, facultyEmail: string) => void;
}

export function AssignStudentModal({
  open,
  faculties,
  defaultFacultyEmail,
  onClose,
  onAssign,
}: AssignStudentModalProps) {
  const [studentName, setStudentName] = useState('');
  const [studentEmail, setStudentEmail] = useState('');
  const [facultyEmail, setFacultyEmail] = useState(
    defaultFacultyEmail || faculties[0]?.email || ''
  );

  useEffect(() => {
    if (open) {
      setFacultyEmail(defaultFacultyEmail || faculties[0]?.email || '');
    }
  }, [open, defaultFacultyEmail, faculties]);

  if (!open) return null;

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (!studentName.trim() || !studentEmail.trim() || !facultyEmail) return;
    onAssign(studentName.trim(), studentEmail.trim().toLowerCase(), facultyEmail);
    setStudentName('');
    setStudentEmail('');
    onClose();
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/60" onClick={onClose}>
      <form
        onSubmit={handleSubmit}
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-[420px] rounded-[14px] p-6"
        style={{
          backgroundColor: 'var(--bg-raised)',
          border: '1px solid var(--border-strong)',
          boxShadow: 'var(--shadow-floating)',
        }}
      >
        <h2 className="text-heading-brand mb-1" style={{ color: 'var(--text-primary)' }}>
          Assign Student to Faculty
        </h2>
        <p className="text-body-small mb-4" style={{ color: 'var(--text-secondary)' }}>
          Only Super Admins can add students or assign them to a faculty invigilator.
        </p>

        <div className="space-y-3">
          <div>
            <label htmlFor="stu-name" className="block text-body-small mb-1" style={{ color: 'var(--text-secondary)' }}>
              Student Name
            </label>
            <input
              id="stu-name"
              type="text"
              required
              value={studentName}
              onChange={(e) => setStudentName(e.target.value)}
              placeholder="Ishaan Verma…"
              className="w-full h-10 px-3 rounded-[10px] text-body-regular"
              style={{
                backgroundColor: 'var(--bg-canvas)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            />
          </div>
          <div>
            <label htmlFor="stu-email" className="block text-body-small mb-1" style={{ color: 'var(--text-secondary)' }}>
              Student Gmail ID
            </label>
            <input
              id="stu-email"
              type="email"
              required
              spellCheck={false}
              value={studentEmail}
              onChange={(e) => setStudentEmail(e.target.value)}
              placeholder="ishaan.2300250@klu.edu…"
              className="w-full h-10 px-3 rounded-[10px] text-body-regular"
              style={{
                backgroundColor: 'var(--bg-canvas)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            />
          </div>
          <div>
            <label htmlFor="stu-fac" className="block text-body-small mb-1" style={{ color: 'var(--text-secondary)' }}>
              Assign Under Faculty
            </label>
            <select
              id="stu-fac"
              value={facultyEmail}
              onChange={(e) => setFacultyEmail(e.target.value)}
              className="w-full h-10 px-3 rounded-[10px] text-body-regular"
              style={{
                backgroundColor: 'var(--bg-canvas)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            >
              {faculties.map((f) => (
                <option key={f.email} value={f.email}>
                  {f.name} ({f.email})
                </option>
              ))}
            </select>
          </div>
        </div>

        <div className="flex justify-end gap-2 mt-5">
          <button
            type="button"
            onClick={onClose}
            className="btn-transition h-9 px-4 rounded-[10px] text-body-regular"
            style={{
              backgroundColor: 'var(--bg-field-canvas)',
              color: 'var(--text-secondary)',
            }}
          >
            Cancel
          </button>
          <button
            type="submit"
            className="btn-transition h-9 px-4 rounded-[10px] text-body-regular font-medium"
            style={{
              backgroundColor: 'var(--bg-primary)',
              color: 'var(--text-on-primary)',
            }}
          >
            Save Assignment
          </button>
        </div>
      </form>
    </div>
  );
}
