import { useEffect, useMemo, useState } from 'react';
import {
  type AuditLogEntry,
  type AuthAccount,
  type FacultyRecord,
  type SecurityIncidentRecord,
  type StudentSessionRecord,
} from '../data/mockData';
import {
  IconCamera,
  IconCheck,
  IconMoon,
  IconPlus,
  IconPowerExit,
  IconSearch,
  IconShieldAlert,
  IconSun,
  IconUserPlus,
} from './Icons';

/* ═══════════════════════════════════════════════════════════════════════════
   1. SECURITY ALERTS — SPLIT EVIDENCE TRIAGE CONSOLE
   ═══════════════════════════════════════════════════════════════════════════ */

interface SecurityAlertsViewProps {
  incidents: SecurityIncidentRecord[];
  onAuthorizeRecheck: (inc: SecurityIncidentRecord) => void;
  onRemoteExitFromIncident: (inc: SecurityIncidentRecord) => void;
  onOpenSession: (sessionId: string) => void;
}

export function SecurityAlertsView({
  incidents,
  onAuthorizeRecheck,
  onRemoteExitFromIncident,
  onOpenSession,
}: SecurityAlertsViewProps) {
  const [filter, setFilter] = useState<'all' | 'pending' | 'resolved'>('all');
  const [selectedId, setSelectedId] = useState<string | null>(
    incidents[0]?.incidentId ?? null
  );

  const filtered = useMemo(() => {
    return incidents.filter((i) => {
      if (filter === 'pending') return i.reviewStatus === 'PENDING_REVIEW';
      if (filter === 'resolved') return i.reviewStatus !== 'PENDING_REVIEW';
      return true;
    });
  }, [incidents, filter]);

  useEffect(() => {
    if (filtered.length > 0 && !filtered.some((i) => i.incidentId === selectedId)) {
      setSelectedId(filtered[0].incidentId);
    }
  }, [filtered, selectedId]);

  const activeIncident =
    filtered.find((i) => i.incidentId === selectedId) ?? filtered[0] ?? null;

  const pendingCount = incidents.filter((i) => i.reviewStatus === 'PENDING_REVIEW').length;
  const resolvedCount = incidents.length - pendingCount;

  return (
    <div className="flex-1 flex flex-col min-h-0">
      {/* Filter Sub-bar */}
      <div
        className="h-[52px] px-[18px] flex items-center justify-between gap-4 shrink-0"
        style={{ borderBottom: '1px solid var(--border-default)' }}
      >
        <div className="flex items-center gap-1.5">
          {[
            { id: 'all' as const, label: 'All Incidents', count: incidents.length },
            { id: 'pending' as const, label: 'Pending Review', count: pendingCount },
            { id: 'resolved' as const, label: 'Authorized / Resolved', count: resolvedCount },
          ].map((tab) => {
            const active = filter === tab.id;
            return (
              <button
                key={tab.id}
                type="button"
                onClick={() => setFilter(tab.id)}
                className="btn-transition h-8 px-3 rounded-[8px] inline-flex items-center gap-2 text-body-small"
                style={{
                  backgroundColor: active ? 'var(--bg-nav-active)' : 'transparent',
                  color: active ? 'var(--text-primary)' : 'var(--text-secondary)',
                  border: active ? '1px solid var(--border-strong)' : '1px solid transparent',
                }}
              >
                <span>{tab.label}</span>
                <span
                  className="font-mono-data text-[11px] px-1.5 py-0.5 rounded-[5px]"
                  style={{
                    backgroundColor: 'var(--bg-field-canvas)',
                    color: 'var(--text-secondary)',
                  }}
                >
                  {tab.count}
                </span>
              </button>
            );
          })}
        </div>

        <div className="hidden md:flex items-center gap-2 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
          <IconCamera size={14} />
          <span>Auto-captured at 960×540 JPEG in Firestore</span>
        </div>
      </div>

      {filtered.length === 0 ? (
        <div className="p-12 text-center">
          <div className="text-heading-brand mb-1" style={{ color: 'var(--text-primary)' }}>
            No incidents in this queue
          </div>
          <p className="text-body-regular" style={{ color: 'var(--text-secondary)' }}>
            All monitored student workstations are operating cleanly.
          </p>
        </div>
      ) : (
        <div className="flex-1 grid grid-cols-1 lg:grid-cols-12 min-h-0">
          {/* Left Incident Queue */}
          <div
            className="lg:col-span-5 p-[18px] space-y-2.5 overflow-y-auto"
            style={{ borderRight: '1px solid var(--border-default)' }}
          >
            {filtered.map((inc) => {
              const isSelected = activeIncident?.incidentId === inc.incidentId;
              const isPending = inc.reviewStatus === 'PENDING_REVIEW';
              return (
                <button
                  key={inc.incidentId}
                  type="button"
                  onClick={() => setSelectedId(inc.incidentId)}
                  className="btn-transition w-full text-left rounded-[12px] p-4 relative overflow-hidden"
                  style={{
                    backgroundColor: isSelected ? 'var(--bg-nav-active)' : 'var(--bg-raised)',
                    border: isSelected
                      ? '1px solid var(--border-strong)'
                      : '1px solid var(--border-default)',
                    boxShadow: isSelected ? 'var(--shadow-raised)' : 'var(--shadow-card)',
                  }}
                >
                  {/* Left severity accent strip */}
                  <span
                    aria-hidden="true"
                    className="absolute left-0 top-0 bottom-0 w-[3px]"
                    style={{
                      backgroundColor: isPending
                        ? 'var(--status-danger-fg)'
                        : 'var(--status-success-fg)',
                    }}
                  />

                  <div className="flex items-center justify-between gap-2 mb-1.5">
                    <span
                      className="text-label-caps px-2 py-0.5 rounded-[6px]"
                      style={{
                        backgroundColor: isPending
                          ? 'var(--status-danger-bg)'
                          : 'var(--status-success-bg)',
                        color: isPending
                          ? 'var(--status-danger-fg)'
                          : 'var(--status-success-fg)',
                      }}
                    >
                      {isPending ? 'Pending Review' : 'Recheck Approved'}
                    </span>
                    <span
                      className="font-mono-data text-[11.5px]"
                      style={{ color: 'var(--text-tertiary)' }}
                    >
                      {inc.incidentId} · {inc.capturedAtLabel}
                    </span>
                  </div>

                  <div className="text-body-medium" style={{ color: 'var(--text-primary)' }}>
                    {inc.studentName}
                  </div>
                  <div
                    className="font-mono-data text-[11.5px] mt-0.5"
                    style={{ color: 'var(--text-secondary)' }}
                  >
                    {inc.machineName} · {inc.windowsUser}
                  </div>

                  <div className="mt-2.5 flex items-center justify-between gap-2">
                    <span
                      className="font-mono-data text-[11px] px-2 py-0.5 rounded-[6px] truncate"
                      style={{
                        backgroundColor: 'var(--bg-field-canvas)',
                        color: 'var(--text-primary)',
                      }}
                    >
                      {inc.processName}
                    </span>
                    <span className="text-body-small shrink-0" style={{ color: 'var(--text-tertiary)' }}>
                      {inc.snapshotSizeKb} KB JPEG
                    </span>
                  </div>
                </button>
              );
            })}
          </div>

          {/* Right Live Evidence & Action Panel */}
          {activeIncident && (
            <div className="lg:col-span-7 p-6 flex flex-col justify-between gap-5">
              <div>
                <div className="flex flex-wrap items-start justify-between gap-3 mb-4">
                  <div>
                    <div
                      className="text-label-caps mb-1"
                      style={{ color: 'var(--text-tertiary)' }}
                    >
                      Evidence Snapshot · {activeIncident.category}
                    </div>
                    <h2 className="text-heading-page" style={{ color: 'var(--text-primary)' }}>
                      {activeIncident.studentName}
                    </h2>
                    <div
                      className="font-mono-data text-[12px]"
                      style={{ color: 'var(--text-secondary)' }}
                    >
                      {activeIncident.studentEmail} · {activeIncident.machineName} (
                      {activeIncident.windowsUser})
                    </div>
                  </div>

                  <button
                    type="button"
                    onClick={() => onOpenSession(activeIncident.sessionId)}
                    className="btn-transition h-8 px-3 rounded-[8px] text-body-small"
                    style={{
                      backgroundColor: 'var(--bg-field-canvas)',
                      color: 'var(--text-primary)',
                      border: '1px solid var(--border-default)',
                    }}
                  >
                    Inspect Session &amp; PIN
                  </button>
                </div>

                {/* Desktop Capture Preview */}
                <div
                  className="rounded-[12px] overflow-hidden aspect-video relative flex flex-col justify-between p-4"
                  style={{
                    background: 'linear-gradient(145deg, #090b10 0%, #151b26 100%)',
                    border: '1px solid var(--border-strong)',
                    boxShadow: 'var(--shadow-card)',
                  }}
                >
                  <div className="flex items-center justify-between font-mono-data text-[11px] text-slate-400">
                    <span>
                      {activeIncident.machineName} · {activeIncident.snapshotWidth}×
                      {activeIncident.snapshotHeight} JPEG
                    </span>
                    <span>{activeIncident.capturedAtLabel}</span>
                  </div>

                  <div className="mx-auto my-auto max-w-[360px] rounded-[10px] bg-[#1b1014]/95 border border-red-500/50 p-4 text-center">
                    <div className="font-mono-data text-[11px] font-semibold uppercase tracking-wider text-red-400 mb-1">
                      Watchdog Trigger: {activeIncident.processName}
                    </div>
                    <div className="text-[13px] font-medium text-white">
                      {activeIncident.category}
                    </div>
                    <div className="text-[11.5px] text-slate-300 mt-1">
                      ExamWebView concealed locally before upload.
                    </div>
                  </div>

                  <div className="flex items-center justify-between font-mono-data text-[11px] text-slate-400">
                    <span>incidentSnapshots/{activeIncident.incidentId}</span>
                    <span>{activeIncident.snapshotSizeKb} KB</span>
                  </div>
                </div>

                {/* Forensic Breakdown */}
                <div
                  className="mt-4 rounded-[12px] p-4"
                  style={{
                    backgroundColor: 'var(--bg-raised)',
                    border: '1px solid var(--border-default)',
                  }}
                >
                  <div className="text-body-medium mb-1" style={{ color: 'var(--text-primary)' }}>
                    Detection Summary
                  </div>
                  <p className="text-body-regular" style={{ color: 'var(--text-secondary)' }}>
                    {activeIncident.details}
                  </p>
                </div>
              </div>

              {/* Action Bar */}
              <div
                className="pt-4 flex flex-wrap items-center justify-between gap-3"
                style={{ borderTop: '1px solid var(--border-default)' }}
              >
                <div className="text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                  Approve recheck after verifying the remote tool is closed, or terminate remotely.
                </div>
                <div className="flex items-center gap-2.5">
                  <button
                    type="button"
                    disabled={activeIncident.reviewStatus !== 'PENDING_REVIEW'}
                    onClick={() => onAuthorizeRecheck(activeIncident)}
                    className="btn-transition h-9 px-4 rounded-[10px] inline-flex items-center gap-2 text-body-small font-medium disabled:opacity-45"
                    style={{
                      backgroundColor: 'var(--status-success-bg)',
                      color: 'var(--status-success-fg)',
                    }}
                  >
                    <IconShieldAlert size={15} />
                    <span>
                      {activeIncident.reviewStatus === 'PENDING_REVIEW'
                        ? 'Authorize Recheck'
                        : 'Recheck Approved'}
                    </span>
                  </button>

                  <button
                    type="button"
                    onClick={() => onRemoteExitFromIncident(activeIncident)}
                    className="btn-transition h-9 px-4 rounded-[10px] inline-flex items-center gap-2 text-body-small font-medium"
                    style={{
                      backgroundColor: 'var(--status-danger-bg)',
                      color: 'var(--status-danger-fg)',
                    }}
                  >
                    <IconPowerExit size={15} />
                    <span>Remote Exit</span>
                  </button>
                </div>
              </div>
            </div>
          )}
        </div>
      )}
    </div>
  );
}

/* ═══════════════════════════════════════════════════════════════════════════
   2. FACULTY ACCESS — MASTER FACULTY LIST + SUB-FACULTY STUDENT ROSTER
   (Super Admin adds Faculty AND manages students inside each Faculty sub-panel)
   ═══════════════════════════════════════════════════════════════════════════ */

interface FacultyAccessViewProps {
  faculties: FacultyRecord[];
  sessions: StudentSessionRecord[];
  onToggleFaculty: (email: string) => void;
  onOpenAddFaculty: () => void;
  onOpenAssignToFaculty: (facultyEmail: string) => void;
  onReassignStudent: (sessionId: string, facultyEmail: string) => void;
}

export function FacultyAccessView({
  faculties,
  sessions,
  onToggleFaculty,
  onOpenAddFaculty,
  onOpenAssignToFaculty,
  onReassignStudent,
}: FacultyAccessViewProps) {
  const [selectedFacultyEmail, setSelectedFacultyEmail] = useState<string>(
    faculties[0]?.email ?? ''
  );

  const selectedFaculty =
    faculties.find((f) => f.email === selectedFacultyEmail) ?? faculties[0] ?? null;

  const facultyStudents = useMemo(
    () =>
      selectedFaculty
        ? sessions.filter((s) => s.assignedFacultyEmail === selectedFaculty.email)
        : [],
    [sessions, selectedFaculty]
  );

  const unassignedStudents = useMemo(
    () => sessions.filter((s) => s.assignedFacultyEmail === 'UNASSIGNED'),
    [sessions]
  );

  return (
    <div className="flex-1 grid grid-cols-1 lg:grid-cols-12 min-h-0">
      {/* Left Master Column: Faculty List */}
      <div
        className="lg:col-span-5 p-[18px] flex flex-col gap-3"
        style={{ borderRight: '1px solid var(--border-default)' }}
      >
        <div className="flex items-center justify-between gap-2 pb-2">
          <div>
            <h2 className="text-heading-brand" style={{ color: 'var(--text-primary)' }}>
              Faculties ({faculties.length})
            </h2>
            <p className="text-body-small" style={{ color: 'var(--text-tertiary)' }}>
              Select a faculty to manage their students &amp; permissions
            </p>
          </div>
          <button
            type="button"
            onClick={onOpenAddFaculty}
            className="btn-transition h-9 px-3 rounded-[10px] inline-flex items-center gap-1.5 text-body-small font-medium"
            style={{
              backgroundColor: 'var(--bg-primary)',
              color: 'var(--text-on-primary)',
            }}
          >
            <IconPlus size={14} />
            <span>Add Faculty</span>
          </button>
        </div>

        <div className="space-y-2">
          {faculties.map((fac) => {
            const count = sessions.filter((s) => s.assignedFacultyEmail === fac.email).length;
            const isSelected = selectedFaculty?.email === fac.email;
            return (
              <div
                key={fac.email}
                onClick={() => setSelectedFacultyEmail(fac.email)}
                role="button"
                tabIndex={0}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    setSelectedFacultyEmail(fac.email);
                  }
                }}
                className="btn-transition rounded-[12px] p-4 flex items-center justify-between gap-3 cursor-pointer"
                style={{
                  backgroundColor: isSelected ? 'var(--bg-nav-active)' : 'var(--bg-raised)',
                  border: isSelected
                    ? '1px solid var(--border-strong)'
                    : '1px solid var(--border-default)',
                  boxShadow: isSelected ? 'var(--shadow-raised)' : 'var(--shadow-card)',
                }}
              >
                <div className="min-w-0">
                  <div className="flex items-center gap-2">
                    <span className="text-body-medium truncate" style={{ color: 'var(--text-primary)' }}>
                      {fac.name}
                    </span>
                    <span
                      className="font-mono-data text-[11px] px-1.5 py-0.5 rounded-[5px]"
                      style={{
                        backgroundColor: 'var(--bg-field-canvas)',
                        color: 'var(--text-secondary)',
                      }}
                    >
                      {count}
                    </span>
                  </div>
                  <div
                    className="font-mono-data text-[11.5px] truncate mt-0.5"
                    style={{ color: 'var(--text-tertiary)' }}
                  >
                    {fac.email}
                  </div>
                  <div className="text-body-small mt-0.5 truncate" style={{ color: 'var(--text-secondary)' }}>
                    {fac.department}
                  </div>
                </div>

                {/* Tactile Enable / Disable Pill Switch */}
                <button
                  type="button"
                  role="switch"
                  aria-checked={fac.enabled}
                  aria-label={`Toggle access for ${fac.name}`}
                  onClick={(e) => {
                    e.stopPropagation();
                    onToggleFaculty(fac.email);
                  }}
                  className="btn-transition shrink-0 inline-flex items-center gap-2 h-7 px-2.5 rounded-full"
                  style={{
                    backgroundColor: fac.enabled
                      ? 'var(--status-success-bg)'
                      : 'var(--status-danger-bg)',
                    color: fac.enabled
                      ? 'var(--status-success-fg)'
                      : 'var(--status-danger-fg)',
                  }}
                >
                  <span
                    className="w-2 h-2 rounded-full"
                    style={{
                      backgroundColor: fac.enabled
                        ? 'var(--status-success-fg)'
                        : 'var(--status-danger-fg)',
                    }}
                  />
                  <span className="text-label-caps">
                    {fac.enabled ? 'Enabled' : 'Disabled'}
                  </span>
                </button>
              </div>
            );
          })}
        </div>
      </div>

      {/* Right Sub-Faculty Detail Column: Students Assigned Under Selected Faculty */}
      <div className="lg:col-span-7 p-6 flex flex-col gap-5">
        {selectedFaculty ? (
          <>
            <div
              className="rounded-[12px] p-5 flex flex-wrap items-center justify-between gap-4"
              style={{
                backgroundColor: 'var(--bg-raised)',
                border: '1px solid var(--border-default)',
                boxShadow: 'var(--shadow-card)',
              }}
            >
              <div>
                <div className="flex items-center gap-2.5">
                  <h3 className="text-heading-page" style={{ color: 'var(--text-primary)' }}>
                    {selectedFaculty.name}
                  </h3>
                  <span
                    className="text-label-caps px-2 py-0.5 rounded-[6px]"
                    style={{
                      backgroundColor: selectedFaculty.enabled
                        ? 'var(--status-success-bg)'
                        : 'var(--status-danger-bg)',
                      color: selectedFaculty.enabled
                        ? 'var(--status-success-fg)'
                        : 'var(--status-danger-fg)',
                    }}
                  >
                    {selectedFaculty.enabled ? 'Active Access' : 'Access Disabled'}
                  </span>
                </div>
                <div
                  className="font-mono-data text-[12px] mt-1"
                  style={{ color: 'var(--text-secondary)' }}
                >
                  {selectedFaculty.email} · {selectedFaculty.department}
                </div>
              </div>

              <button
                type="button"
                onClick={() => onOpenAssignToFaculty(selectedFaculty.email)}
                className="btn-transition h-9 px-3.5 rounded-[10px] inline-flex items-center gap-2 text-body-small font-medium"
                style={{
                  backgroundColor: 'var(--bg-primary)',
                  color: 'var(--text-on-primary)',
                }}
              >
                <IconUserPlus size={15} />
                <span>Add Student to {selectedFaculty.name.split(' ').slice(-1)[0]}</span>
              </button>
            </div>

            {/* Sub-Faculty Assigned Students List */}
            <div>
              <div className="flex items-center justify-between mb-2.5">
                <span className="text-body-medium" style={{ color: 'var(--text-primary)' }}>
                  Students Under {selectedFaculty.name} ({facultyStudents.length})
                </span>
                <span className="text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                  Only {selectedFaculty.name} and Super Admin can monitor &amp; exit these students
                </span>
              </div>

              {facultyStudents.length === 0 ? (
                <div
                  className="rounded-[12px] p-8 text-center"
                  style={{
                    backgroundColor: 'var(--bg-raised)',
                    border: '1px dashed var(--border-strong)',
                  }}
                >
                  <p className="text-body-regular mb-3" style={{ color: 'var(--text-secondary)' }}>
                    No students are assigned under {selectedFaculty.name} yet.
                  </p>
                  <button
                    type="button"
                    onClick={() => onOpenAssignToFaculty(selectedFaculty.email)}
                    className="btn-transition h-8 px-3 rounded-[8px] text-body-small"
                    style={{
                      backgroundColor: 'var(--bg-field-canvas)',
                      color: 'var(--text-primary)',
                    }}
                  >
                    + Assign First Student
                  </button>
                </div>
              ) : (
                <div
                  className="rounded-[12px] overflow-hidden"
                  style={{
                    backgroundColor: 'var(--bg-raised)',
                    border: '1px solid var(--border-default)',
                    boxShadow: 'var(--shadow-card)',
                  }}
                >
                  <table className="w-full border-collapse text-left">
                    <thead>
                      <tr
                        className="h-9"
                        style={{ borderBottom: '1px solid var(--border-default)' }}
                      >
                        <th className="px-4 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                          Student
                        </th>
                        <th className="px-4 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                          Gmail ID
                        </th>
                        <th className="px-4 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                          Workstation
                        </th>
                        <th className="px-4 text-body-small text-right" style={{ color: 'var(--text-tertiary)' }}>
                          Access Control
                        </th>
                      </tr>
                    </thead>
                    <tbody>
                      {facultyStudents.map((stu) => (
                        <tr
                          key={stu.sessionId}
                          className="h-[52px] hover:bg-[var(--bg-row-hover)]"
                          style={{ borderBottom: '1px solid var(--border-default)' }}
                        >
                          <td className="px-4 text-body-medium" style={{ color: 'var(--text-primary)' }}>
                            {stu.studentName}
                          </td>
                          <td
                            className="px-4 font-mono-data text-[12px]"
                            style={{ color: 'var(--text-secondary)' }}
                          >
                            {stu.studentEmail}
                          </td>
                          <td
                            className="px-4 font-mono-data text-[12px]"
                            style={{ color: 'var(--text-tertiary)' }}
                          >
                            {stu.machineName}
                          </td>
                          <td className="px-4 text-right">
                            <button
                              type="button"
                              onClick={() => onReassignStudent(stu.sessionId, 'UNASSIGNED')}
                              className="btn-transition h-7 px-2.5 rounded-[7px] text-body-small"
                              style={{
                                backgroundColor: 'var(--bg-field-canvas)',
                                color: 'var(--text-secondary)',
                              }}
                            >
                              Unassign
                            </button>
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>

            {/* Quick Assign from Unassigned Pool */}
            {unassignedStudents.length > 0 && (
              <div>
                <div className="text-body-small mb-2" style={{ color: 'var(--status-warn-fg)' }}>
                  Unassigned Students Ready to Add ({unassignedStudents.length})
                </div>
                <div className="space-y-2">
                  {unassignedStudents.map((u) => (
                    <div
                      key={u.sessionId}
                      className="rounded-[10px] px-4 py-2.5 flex items-center justify-between gap-3"
                      style={{
                        backgroundColor: 'var(--bg-raised)',
                        border: '1px solid var(--border-default)',
                      }}
                    >
                      <div className="min-w-0">
                        <span className="text-body-medium" style={{ color: 'var(--text-primary)' }}>
                          {u.studentName}
                        </span>{' '}
                        <span
                          className="font-mono-data text-[12px]"
                          style={{ color: 'var(--text-tertiary)' }}
                        >
                          ({u.studentEmail})
                        </span>
                      </div>
                      <button
                        type="button"
                        onClick={() => onReassignStudent(u.sessionId, selectedFaculty.email)}
                        className="btn-transition h-7 px-3 rounded-[7px] text-body-small inline-flex items-center gap-1"
                        style={{
                          backgroundColor: 'var(--status-success-bg)',
                          color: 'var(--status-success-fg)',
                        }}
                      >
                        <IconPlus size={12} />
                        <span>Grant to {selectedFaculty.name.split(' ').slice(-1)[0]}</span>
                      </button>
                    </div>
                  ))}
                </div>
              </div>
            )}
          </>
        ) : null}
      </div>
    </div>
  );
}

/* ═══════════════════════════════════════════════════════════════════════════
   3. STUDENT ROSTER — FILTERED DIRECTORY (NO PER-ROW DROPDOWNS)
   ═══════════════════════════════════════════════════════════════════════════ */

interface StudentRosterViewProps {
  sessions: StudentSessionRecord[];
  faculties: FacultyRecord[];
  onReassignFaculty: (sessionId: string, facultyEmail: string) => void;
  onOpenAssignModal: () => void;
}

export function StudentRosterView({
  sessions,
  faculties,
  onReassignFaculty,
  onOpenAssignModal,
}: StudentRosterViewProps) {
  const [facultyTab, setFacultyTab] = useState<string>('ALL');
  const [rosterSearch, setRosterSearch] = useState('');
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set());
  const [bulkFacultyEmail, setBulkFacultyEmail] = useState<string>(
    faculties[0]?.email ?? 'UNASSIGNED'
  );

  const filtered = useMemo(() => {
    const q = rosterSearch.trim().toLowerCase();
    return sessions.filter((s) => {
      if (facultyTab !== 'ALL' && s.assignedFacultyEmail !== facultyTab) return false;
      if (!q) return true;
      return (
        s.studentName.toLowerCase().includes(q) ||
        s.studentEmail.toLowerCase().includes(q) ||
        s.machineName.toLowerCase().includes(q) ||
        s.assignedFacultyName.toLowerCase().includes(q)
      );
    });
  }, [sessions, facultyTab, rosterSearch]);

  const unassignedCount = sessions.filter(
    (s) => s.assignedFacultyEmail === 'UNASSIGNED'
  ).length;

  const handleBulkAssign = () => {
    selectedIds.forEach((id) => onReassignFaculty(id, bulkFacultyEmail));
    setSelectedIds(new Set());
  };

  return (
    <div className="flex-1 flex flex-col">
      {/* Faculty Filter Pills */}
      <div
        className="no-scrollbar px-[18px] py-3 flex items-center gap-2 overflow-x-auto"
        style={{ borderBottom: '1px solid var(--border-default)' }}
      >
        <button
          type="button"
          onClick={() => setFacultyTab('ALL')}
          className="btn-transition h-8 px-3 rounded-[8px] inline-flex items-center gap-2 text-body-small"
          style={{
            backgroundColor: facultyTab === 'ALL' ? 'var(--bg-nav-active)' : 'transparent',
            color: facultyTab === 'ALL' ? 'var(--text-primary)' : 'var(--text-secondary)',
            border:
              facultyTab === 'ALL'
                ? '1px solid var(--border-strong)'
                : '1px solid transparent',
          }}
        >
          <span>All Students</span>
          <span
            className="font-mono-data text-[11px] px-1.5 py-0.5 rounded-[5px]"
            style={{ backgroundColor: 'var(--bg-field-canvas)' }}
          >
            {sessions.length}
          </span>
        </button>

        {faculties.map((f) => {
          const count = sessions.filter((s) => s.assignedFacultyEmail === f.email).length;
          const active = facultyTab === f.email;
          return (
            <button
              key={f.email}
              type="button"
              onClick={() => setFacultyTab(f.email)}
              className="btn-transition h-8 px-3 rounded-[8px] inline-flex items-center gap-2 text-body-small"
              style={{
                backgroundColor: active ? 'var(--bg-nav-active)' : 'transparent',
                color: active ? 'var(--text-primary)' : 'var(--text-secondary)',
                border: active
                  ? '1px solid var(--border-strong)'
                  : '1px solid transparent',
              }}
            >
              <span>{f.name}</span>
              <span
                className="font-mono-data text-[11px] px-1.5 py-0.5 rounded-[5px]"
                style={{ backgroundColor: 'var(--bg-field-canvas)' }}
              >
                {count}
              </span>
            </button>
          );
        })}

        <button
          type="button"
          onClick={() => setFacultyTab('UNASSIGNED')}
          className="btn-transition h-8 px-3 rounded-[8px] inline-flex items-center gap-2 text-body-small"
          style={{
            backgroundColor:
              facultyTab === 'UNASSIGNED' ? 'var(--bg-nav-active)' : 'transparent',
            color:
              unassignedCount > 0 ? 'var(--status-warn-fg)' : 'var(--text-secondary)',
            border:
              facultyTab === 'UNASSIGNED'
                ? '1px solid var(--border-strong)'
                : '1px solid transparent',
          }}
        >
          <span>Unassigned</span>
          <span
            className="font-mono-data text-[11px] px-1.5 py-0.5 rounded-[5px]"
            style={{ backgroundColor: 'var(--bg-field-canvas)' }}
          >
            {unassignedCount}
          </span>
        </button>
      </div>

      {/* Search + Bulk Reassign Toolbar */}
      <div className="px-[18px] py-4 flex flex-wrap items-center justify-between gap-3">
        <div
          className="w-[260px] h-9 rounded-[10px] flex items-center gap-2 px-3"
          style={{
            backgroundColor: 'var(--bg-field-canvas)',
            border: '1px solid var(--border-default)',
          }}
        >
          <IconSearch size={15} style={{ color: 'var(--icon-muted)' }} />
          <input
            type="text"
            value={rosterSearch}
            onChange={(e) => setRosterSearch(e.target.value)}
            placeholder="Search student or Gmail…"
            aria-label="Search student roster"
            className="w-full bg-transparent border-0 outline-none text-body-regular"
            style={{ color: 'var(--text-primary)' }}
          />
        </div>

        <div className="flex flex-wrap items-center gap-2.5">
          {selectedIds.size > 0 && (
            <div
              className="flex items-center gap-2 px-3 h-9 rounded-[10px]"
              style={{
                backgroundColor: 'var(--bg-raised)',
                border: '1px solid var(--border-strong)',
              }}
            >
              <span className="text-body-small" style={{ color: 'var(--text-secondary)' }}>
                Move {selectedIds.size} to:
              </span>
              <select
                aria-label="Target faculty for bulk assignment"
                value={bulkFacultyEmail}
                onChange={(e) => setBulkFacultyEmail(e.target.value)}
                className="bg-transparent text-body-small outline-none"
                style={{ color: 'var(--text-primary)' }}
              >
                {faculties.map((f) => (
                  <option key={f.email} value={f.email}>
                    {f.name}
                  </option>
                ))}
                <option value="UNASSIGNED">Unassigned</option>
              </select>
              <button
                type="button"
                onClick={handleBulkAssign}
                className="btn-transition h-7 px-2.5 rounded-[7px] text-body-small inline-flex items-center gap-1"
                style={{
                  backgroundColor: 'var(--bg-primary)',
                  color: 'var(--text-on-primary)',
                }}
              >
                <IconCheck size={12} />
                <span>Apply</span>
              </button>
            </div>
          )}

          <button
            type="button"
            onClick={onOpenAssignModal}
            className="btn-transition h-9 px-3.5 rounded-[10px] inline-flex items-center gap-2 text-body-small font-medium"
            style={{
              backgroundColor: 'var(--bg-primary)',
              color: 'var(--text-on-primary)',
            }}
          >
            <IconPlus size={15} />
            <span>Add &amp; Assign Student</span>
          </button>
        </div>
      </div>

      {/* Clean Roster Directory Table (Static Faculty Pills, No Ugly Row Dropdowns) */}
      <div className="px-[18px] pb-6">
        <div
          className="rounded-[12px] overflow-x-auto"
          style={{
            backgroundColor: 'var(--bg-raised)',
            border: '1px solid var(--border-default)',
            boxShadow: 'var(--shadow-card)',
          }}
        >
          <table className="w-full min-w-[760px] border-collapse text-left">
            <thead>
              <tr className="h-10" style={{ borderBottom: '1px solid var(--border-default)' }}>
                <th scope="col" className="w-12 pl-4">
                  <input
                    type="checkbox"
                    aria-label="Select all filtered students"
                    checked={
                      filtered.length > 0 &&
                      filtered.every((s) => selectedIds.has(s.sessionId))
                    }
                    onChange={() => {
                      if (
                        filtered.length > 0 &&
                        filtered.every((s) => selectedIds.has(s.sessionId))
                      ) {
                        setSelectedIds(new Set());
                      } else {
                        setSelectedIds(new Set(filtered.map((s) => s.sessionId)));
                      }
                    }}
                    className="klyro-checkbox"
                  />
                </th>
                <th scope="col" className="px-3 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                  Student
                </th>
                <th scope="col" className="px-3 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                  Student Gmail
                </th>
                <th scope="col" className="px-3 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                  Workstation / OS User
                </th>
                <th scope="col" className="px-3 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                  Assigned Faculty
                </th>
                <th scope="col" className="px-4 text-body-small text-right" style={{ color: 'var(--text-tertiary)' }}>
                  Session State
                </th>
              </tr>
            </thead>
            <tbody>
              {filtered.map((s) => {
                const isUnassigned = s.assignedFacultyEmail === 'UNASSIGNED';
                return (
                  <tr
                    key={s.sessionId}
                    className="h-[56px] hover:bg-[var(--bg-row-hover)]"
                    style={{ borderBottom: '1px solid var(--border-default)' }}
                  >
                    <td className="pl-4">
                      <input
                        type="checkbox"
                        aria-label={`Select ${s.studentName}`}
                        checked={selectedIds.has(s.sessionId)}
                        onChange={() => {
                          setSelectedIds((prev) => {
                            const next = new Set(prev);
                            if (next.has(s.sessionId)) next.delete(s.sessionId);
                            else next.add(s.sessionId);
                            return next;
                          });
                        }}
                        className="klyro-checkbox"
                      />
                    </td>
                    <td className="px-3 text-body-medium" style={{ color: 'var(--text-primary)' }}>
                      {s.studentName}
                    </td>
                    <td
                      className="px-3 font-mono-data text-[12px]"
                      style={{ color: 'var(--text-secondary)' }}
                    >
                      {s.studentEmail}
                    </td>
                    <td
                      className="px-3 font-mono-data text-[12px]"
                      style={{ color: 'var(--text-tertiary)' }}
                    >
                      {s.machineName} · {s.windowsUser}
                    </td>
                    <td className="px-3">
                      <span
                        className="inline-flex items-center gap-2 px-2.5 py-1 rounded-[7px] text-body-small"
                        style={{
                          backgroundColor: isUnassigned
                            ? 'var(--status-warn-bg)'
                            : 'var(--bg-field-canvas)',
                          color: isUnassigned
                            ? 'var(--status-warn-fg)'
                            : 'var(--text-primary)',
                        }}
                      >
                        <span>{s.assignedFacultyName}</span>
                      </span>
                    </td>
                    <td className="px-4 text-right">
                      <span
                        className="text-label-caps px-2 py-0.5 rounded-[6px]"
                        style={{
                          backgroundColor:
                            s.status === 'ACTIVE'
                              ? 'var(--status-success-bg)'
                              : s.status === 'RESTRICTED'
                              ? 'var(--status-danger-bg)'
                              : 'var(--bg-field-canvas)',
                          color:
                            s.status === 'ACTIVE'
                              ? 'var(--status-success-fg)'
                              : s.status === 'RESTRICTED'
                              ? 'var(--status-danger-fg)'
                              : 'var(--text-tertiary)',
                        }}
                      >
                        {s.status}
                      </span>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}

/* ═══════════════════════════════════════════════════════════════════════════
   4. AUDIT LOGS VIEW
   ═══════════════════════════════════════════════════════════════════════════ */

export function AuditLogsView({ logs }: { logs: AuditLogEntry[] }) {
  return (
    <div className="px-[18px] py-5">
      <div
        className="rounded-[12px] overflow-x-auto"
        style={{
          backgroundColor: 'var(--bg-raised)',
          border: '1px solid var(--border-default)',
          boxShadow: 'var(--shadow-card)',
        }}
      >
        <table className="w-full min-w-[780px] border-collapse text-left">
          <thead>
            <tr className="h-10" style={{ borderBottom: '1px solid var(--border-default)' }}>
              <th scope="col" className="px-4 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                Time
              </th>
              <th scope="col" className="px-4 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                Actor
              </th>
              <th scope="col" className="px-4 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                Event
              </th>
              <th scope="col" className="px-4 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                Target
              </th>
              <th scope="col" className="px-4 text-body-small" style={{ color: 'var(--text-tertiary)' }}>
                Details
              </th>
            </tr>
          </thead>
          <tbody>
            {logs.map((log) => (
              <tr
                key={log.id}
                className="h-[56px] hover:bg-[var(--bg-row-hover)]"
                style={{ borderBottom: '1px solid var(--border-default)' }}
              >
                <td
                  className="px-4 font-mono-data text-[12px]"
                  style={{ color: 'var(--text-tertiary)' }}
                >
                  {log.timestampLabel}
                </td>
                <td className="px-4">
                  <div className="text-body-medium" style={{ color: 'var(--text-primary)' }}>
                    {log.actorName}
                  </div>
                  <div
                    className="font-mono-data text-[11px]"
                    style={{ color: 'var(--text-tertiary)' }}
                  >
                    {log.actorEmail}
                  </div>
                </td>
                <td className="px-4">
                  <span
                    className="font-mono-data text-[11px] font-semibold px-2 py-0.5 rounded-[6px]"
                    style={{
                      backgroundColor: 'var(--bg-field-canvas)',
                      color: 'var(--text-primary)',
                    }}
                  >
                    {log.action}
                  </span>
                </td>
                <td className="px-4 text-body-medium" style={{ color: 'var(--text-primary)' }}>
                  {log.target}
                </td>
                <td className="px-4 text-body-small" style={{ color: 'var(--text-secondary)' }}>
                  {log.details}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

/* ═══════════════════════════════════════════════════════════════════════════
   5. SETTINGS VIEW
   ═══════════════════════════════════════════════════════════════════════════ */

interface SettingsViewProps {
  theme: 'dark' | 'light';
  onSetTheme: (theme: 'dark' | 'light') => void;
  currentUser: AuthAccount;
  onSignOut: () => void;
}

export function SettingsView({
  theme,
  onSetTheme,
  currentUser,
  onSignOut,
}: SettingsViewProps) {
  return (
    <div className="px-[18px] py-6 max-w-[780px] space-y-5">
      <div
        className="rounded-[12px] p-5"
        style={{
          backgroundColor: 'var(--bg-raised)',
          border: '1px solid var(--border-default)',
          boxShadow: 'var(--shadow-card)',
        }}
      >
        <h2 className="text-heading-brand mb-1" style={{ color: 'var(--text-primary)' }}>
          Interface Theme
        </h2>
        <p className="text-body-small mb-4" style={{ color: 'var(--text-secondary)' }}>
          Klyro Obsidian for dark exam halls, or Warm Alabaster off-white for bright daytime
          labs (zero bluish tint).
        </p>

        <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
          <button
            type="button"
            onClick={() => onSetTheme('dark')}
            className="btn-transition p-4 rounded-[10px] text-left flex items-center gap-3"
            style={{
              backgroundColor: theme === 'dark' ? 'var(--bg-nav-active)' : 'var(--bg-canvas)',
              border:
                theme === 'dark'
                  ? '2px solid var(--bg-primary)'
                  : '1px solid var(--border-default)',
            }}
          >
            <IconMoon size={18} />
            <div>
              <div className="text-body-medium" style={{ color: 'var(--text-primary)' }}>
                Klyro Obsidian (Dark)
              </div>
              <div
                className="font-mono-data text-[11.5px]"
                style={{ color: 'var(--text-tertiary)' }}
              >
                #090B10 canvas · #0066FF cobalt
              </div>
            </div>
          </button>

          <button
            type="button"
            onClick={() => onSetTheme('light')}
            className="btn-transition p-4 rounded-[10px] text-left flex items-center gap-3"
            style={{
              backgroundColor: theme === 'light' ? 'var(--bg-nav-active)' : 'var(--bg-canvas)',
              border:
                theme === 'light'
                  ? '2px solid var(--bg-primary)'
                  : '1px solid var(--border-default)',
            }}
          >
            <IconSun size={18} />
            <div>
              <div className="text-body-medium" style={{ color: 'var(--text-primary)' }}>
                Warm Alabaster (Light)
              </div>
              <div
                className="font-mono-data text-[11.5px]"
                style={{ color: 'var(--text-tertiary)' }}
              >
                #F5F5F3 canvas · #141413 ink
              </div>
            </div>
          </button>
        </div>
      </div>

      <div
        className="rounded-[12px] p-5"
        style={{
          backgroundColor: 'var(--bg-raised)',
          border: '1px solid var(--border-default)',
          boxShadow: 'var(--shadow-card)',
        }}
      >
        <div className="flex items-center gap-2 mb-2.5">
          <IconShieldAlert size={16} />
          <h2 className="text-heading-brand" style={{ color: 'var(--text-primary)' }}>
            Proctoring Engine &amp; Account
          </h2>
        </div>
        <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 text-body-small mb-4">
          <div
            className="rounded-[10px] p-3"
            style={{ backgroundColor: 'var(--bg-canvas)', border: '1px solid var(--border-default)' }}
          >
            <div style={{ color: 'var(--text-tertiary)' }}>Exit PIN Standard</div>
            <div className="font-mono-data mt-0.5" style={{ color: 'var(--text-primary)' }}>
              RFC 6238 TOTP · 30s Window
            </div>
          </div>
          <div
            className="rounded-[10px] p-3"
            style={{ backgroundColor: 'var(--bg-canvas)', border: '1px solid var(--border-default)' }}
          >
            <div style={{ color: 'var(--text-tertiary)' }}>Remote Exit Channel</div>
            <div className="font-mono-data mt-0.5" style={{ color: 'var(--text-primary)' }}>
              RTDB SSE Stream (&lt; 1s)
            </div>
          </div>
          <div
            className="rounded-[10px] p-3"
            style={{ backgroundColor: 'var(--bg-canvas)', border: '1px solid var(--border-default)' }}
          >
            <div style={{ color: 'var(--text-tertiary)' }}>Evidence Snapshots</div>
            <div className="font-mono-data mt-0.5" style={{ color: 'var(--text-primary)' }}>
              960×540 JPEG → Firestore
            </div>
          </div>
          <div
            className="rounded-[10px] p-3"
            style={{ backgroundColor: 'var(--bg-canvas)', border: '1px solid var(--border-default)' }}
          >
            <div style={{ color: 'var(--text-tertiary)' }}>Signed In Account</div>
            <div className="font-mono-data mt-0.5 truncate" style={{ color: 'var(--text-primary)' }}>
              {currentUser.email}
            </div>
          </div>
        </div>

        <button
          type="button"
          onClick={onSignOut}
          className="btn-transition h-9 px-4 rounded-[10px] text-body-small font-medium"
          style={{
            backgroundColor: 'var(--status-danger-bg)',
            color: 'var(--status-danger-fg)',
          }}
        >
          Sign Out of Portal
        </button>
      </div>
    </div>
  );
}
