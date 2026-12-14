import { useEffect, useRef, useState } from 'react';
import { type StudentSessionRecord, type SessionStatus } from '../data/mockData';
import { formatDuration } from '../lib/totp';
import {
  IconDotsHorizontal,
  IconLock,
  IconPowerExit,
  IconShieldAlert,
} from './Icons';

interface SessionsTableProps {
  sessions: StudentSessionRecord[];
  selectedIds: Set<string>;
  onToggleSelectAll: () => void;
  onToggleRow: (sessionId: string) => void;
  totpMap: Record<string, { code: string; formatted: string; secondsRemaining: number }>;
  nowMs: number;
  viewMode: 'list' | 'grid';
  onInspectSession: (session: StudentSessionRecord) => void;
  onRequestRemoteExit: (session: StudentSessionRecord) => void;
  onToggleFreeze: (session: StudentSessionRecord) => void;
}

function getStatusStyle(status: SessionStatus) {
  switch (status) {
    case 'ACTIVE':
      return { bg: 'var(--status-success-bg)', fg: 'var(--status-success-fg)' };
    case 'RESTRICTED':
      return { bg: 'var(--status-danger-bg)', fg: 'var(--status-danger-fg)' };
    case 'OFFLINE':
      return { bg: 'var(--status-warn-bg)', fg: 'var(--status-warn-fg)' };
    case 'EXITED':
    default:
      return { bg: 'var(--bg-field-canvas)', fg: 'var(--text-tertiary)' };
  }
}

function getPinBadgeStyle(secondsRemaining: number, status: SessionStatus) {
  if (status === 'EXITED') {
    return { bg: 'var(--bg-field-canvas)', fg: 'var(--text-tertiary)' };
  }
  if (secondsRemaining <= 6) {
    return { bg: 'var(--status-warn-bg)', fg: 'var(--status-warn-fg)' };
  }
  return { bg: 'var(--status-good-bg)', fg: 'var(--status-good-fg)' };
}

export function SessionsTable({
  sessions,
  selectedIds,
  onToggleSelectAll,
  onToggleRow,
  totpMap,
  nowMs,
  viewMode,
  onInspectSession,
  onRequestRemoteExit,
  onToggleFreeze,
}: SessionsTableProps) {
  const headerCheckboxRef = useRef<HTMLInputElement>(null);
  const [openMenuId, setOpenMenuId] = useState<string | null>(null);

  const selectableCount = sessions.length;
  const selectedCount = sessions.filter((s) => selectedIds.has(s.sessionId)).length;
  const allSelected = selectableCount > 0 && selectedCount === selectableCount;
  const isIndeterminate = selectedCount > 0 && selectedCount < selectableCount;

  useEffect(() => {
    if (headerCheckboxRef.current) {
      headerCheckboxRef.current.indeterminate = isIndeterminate;
    }
  }, [isIndeterminate]);

  useEffect(() => {
    const closeMenu = () => setOpenMenuId(null);
    window.addEventListener('click', closeMenu);
    return () => window.removeEventListener('click', closeMenu);
  }, []);

  if (sessions.length === 0) {
    return (
      <div
        className="px-[18px] py-16 text-center"
        style={{ borderTop: '1px solid var(--border-default)' }}
      >
        <div className="text-heading-brand mb-1" style={{ color: 'var(--text-primary)' }}>
          No matching student sessions
        </div>
        <p className="text-body-regular" style={{ color: 'var(--text-secondary)' }}>
          Adjust your tab filter or search query to inspect other connected workstations.
        </p>
      </div>
    );
  }

  if (viewMode === 'grid') {
    return (
      <div className="px-[18px] pb-8 grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-4">
        {sessions.map((s) => {
          const badge = getStatusStyle(s.status);
          const totp = totpMap[s.sessionId];
          const pinStyle = getPinBadgeStyle(totp?.secondsRemaining ?? 30, s.status);
          return (
            <div
              key={s.sessionId}
              className="rounded-[12px] p-4 flex flex-col justify-between gap-3"
              style={{
                backgroundColor: 'var(--bg-raised)',
                border: '1px solid var(--border-default)',
                boxShadow: 'var(--shadow-card)',
              }}
            >
              <div className="flex items-start justify-between gap-2">
                <div className="min-w-0">
                  <div className="flex items-center gap-2">
                    <span className="text-body-medium truncate" style={{ color: 'var(--text-primary)' }}>
                      {s.studentName}
                    </span>
                    {s.duplicateMachine && (
                      <span
                        className="text-label-caps px-1.5 py-0.5 rounded-[5px]"
                        style={{
                          backgroundColor: 'var(--status-danger-bg)',
                          color: 'var(--status-danger-fg)',
                        }}
                      >
                        DUP
                      </span>
                    )}
                  </div>
                  <div className="font-mono-data text-[11.5px] truncate" style={{ color: 'var(--text-tertiary)' }}>
                    {s.studentEmail}
                  </div>
                </div>
                <span
                  className="text-label-caps h-[23px] px-2 rounded-[7px] inline-flex items-center shrink-0"
                  style={{
                    backgroundColor: badge.bg,
                    color: badge.fg,
                  }}
                >
                  {s.status}
                </span>
              </div>

              <div
                className="grid grid-cols-2 gap-2.5 py-2.5 text-body-small"
                style={{
                  borderTop: '1px solid var(--border-default)',
                  borderBottom: '1px solid var(--border-default)',
                }}
              >
                <div>
                  <div style={{ color: 'var(--text-tertiary)' }}>Computer / OS</div>
                  <div className="font-mono-data text-[12px] truncate" style={{ color: 'var(--text-primary)' }}>
                    {s.machineName} · {s.windowsUser}
                  </div>
                </div>
                <div>
                  <div style={{ color: 'var(--text-tertiary)' }}>Active Duration</div>
                  <div className="font-mono-data text-[12.5px]" style={{ color: 'var(--text-primary)' }}>
                    {s.status === 'EXITED' ? 'Ended' : formatDuration(s.startedAtMs, nowMs)}
                  </div>
                </div>
                <div>
                  <div style={{ color: 'var(--text-tertiary)' }}>Assigned Faculty</div>
                  <div className="truncate" style={{ color: 'var(--text-secondary)' }}>
                    {s.assignedFacultyName}
                  </div>
                </div>
                <div>
                  <div style={{ color: 'var(--text-tertiary)' }}>Rotating Exit PIN</div>
                  <div className="mt-0.5">
                    <span
                      className="text-label-score px-2 py-0.5 rounded-[7px] inline-flex items-center"
                      style={{ backgroundColor: pinStyle.bg, color: pinStyle.fg }}
                    >
                      {s.status === 'EXITED' ? 'Closed' : totp?.formatted ?? '--- ---'}
                    </span>
                  </div>
                </div>
              </div>

              <div className="flex items-center justify-between gap-2">
                <button
                  type="button"
                  onClick={() => onInspectSession(s)}
                  className="btn-transition h-8 px-3 rounded-[8px] text-body-small"
                  style={{
                    backgroundColor: 'var(--bg-field-canvas)',
                    color: 'var(--text-primary)',
                    border: '1px solid var(--border-default)',
                  }}
                >
                  Inspect &amp; PIN
                </button>
                {s.status !== 'EXITED' && (
                  <button
                    type="button"
                    onClick={() => onRequestRemoteExit(s)}
                    className="btn-transition h-8 px-3 rounded-[8px] text-body-small inline-flex items-center gap-1.5"
                    style={{
                      backgroundColor: 'var(--status-danger-bg)',
                      color: 'var(--status-danger-fg)',
                    }}
                  >
                    <IconPowerExit size={14} />
                    <span>Remote Exit</span>
                  </button>
                )}
              </div>
            </div>
          );
        })}
      </div>
    );
  }

  return (
    <div className="table-scroll-container w-full">
      <table
        className="table-min-width w-full border-collapse"
        style={{ tableLayout: 'fixed' }}
      >
        {/* Preserves 948px fixed columns + fluid Gmail column (212px at 1440px), widened Faculty so names don't clip */}
        <colgroup>
          <col style={{ width: '66px' }} />
          <col style={{ width: '150px' }} />
          <col style={{ width: '144px' }} />
          <col />
          <col style={{ width: '112px' }} />
          <col style={{ width: '150px' }} />
          <col style={{ width: '84px' }} />
          <col style={{ width: '94px' }} />
          <col style={{ width: '114px' }} />
          <col style={{ width: '34px' }} />
        </colgroup>

        <thead>
          <tr
            className="h-[34px]"
            style={{ borderBottom: '1px solid var(--border-default)' }}
          >
            <th
              scope="col"
              className="sticky-col-1 text-left align-middle"
              style={{ paddingLeft: '19px', paddingRight: 0 }}
            >
              <label className="inline-flex items-center cursor-pointer">
                <input
                  ref={headerCheckboxRef}
                  id="select-all-sessions"
                  type="checkbox"
                  checked={allSelected}
                  onChange={onToggleSelectAll}
                  className="klyro-checkbox"
                />
                <span className="sr-only">Select all student sessions</span>
              </label>
            </th>
            <th
              scope="col"
              className="sticky-col-2 text-left align-middle p-0 text-body-small"
              style={{ color: 'var(--text-tertiary)' }}
            >
              Student
            </th>
            <th
              scope="col"
              className="text-left align-middle p-0 text-body-small"
              style={{ color: 'var(--text-tertiary)' }}
            >
              System / OS User
            </th>
            <th
              scope="col"
              className="text-left align-middle p-0 text-body-small"
              style={{ color: 'var(--text-tertiary)' }}
            >
              Gmail
            </th>
            <th
              scope="col"
              className="text-left align-middle p-0 text-body-small"
              style={{ color: 'var(--text-tertiary)' }}
            >
              Status
            </th>
            <th
              scope="col"
              className="text-left align-middle p-0 text-body-small"
              style={{ color: 'var(--text-tertiary)' }}
            >
              Assigned Faculty
            </th>
            <th
              scope="col"
              className="text-left align-middle p-0 text-body-small"
              style={{ color: 'var(--text-tertiary)' }}
            >
              Active
            </th>
            <th
              scope="col"
              className="text-left align-middle p-0 text-body-small"
              style={{ color: 'var(--text-tertiary)' }}
            >
              Exit PIN
            </th>
            <th
              scope="col"
              className="text-left align-middle p-0 text-body-small"
              style={{ color: 'var(--text-tertiary)' }}
            >
              Signed In
            </th>
            <th
              scope="col"
              className="text-left align-middle"
              style={{ paddingRight: '18px', paddingLeft: 0 }}
            >
              <span className="sr-only">Row actions</span>
            </th>
          </tr>
        </thead>

        <tbody>
          {sessions.map((session) => {
            const isChecked = selectedIds.has(session.sessionId);
            const statusStyle = getStatusStyle(session.status);
            const totp = totpMap[session.sessionId];
            const secLeft = totp?.secondsRemaining ?? 30;
            const pinStyle = getPinBadgeStyle(secLeft, session.status);
            const activeDuration =
              session.status === 'EXITED'
                ? 'Ended'
                : formatDuration(session.startedAtMs, nowMs);

            return (
              <tr
                key={session.sessionId}
                className="h-[61.5px] transition-colors duration-100 hover:bg-[var(--bg-row-hover)]"
                style={{ borderBottom: '1px solid var(--border-default)' }}
              >
                <td
                  className="sticky-col-1 align-middle"
                  style={{ paddingLeft: '19px', paddingRight: 0 }}
                >
                  <label className="inline-flex items-center cursor-pointer">
                    <input
                      id={`select-${session.sessionId}`}
                      type="checkbox"
                      checked={isChecked}
                      onChange={() => onToggleRow(session.sessionId)}
                      className="klyro-checkbox"
                    />
                    <span className="sr-only">Select {session.studentName}</span>
                  </label>
                </td>

                <td className="sticky-col-2 align-middle p-0 pr-2">
                  <button
                    type="button"
                    onClick={() => onInspectSession(session)}
                    className="text-left w-full group cursor-pointer"
                  >
                    <div className="flex items-center gap-1.5 min-w-0">
                      <span
                        className="text-body-medium truncate group-hover:underline"
                        style={{ color: 'var(--text-primary)' }}
                      >
                        {session.studentName}
                      </span>
                      {session.duplicateMachine && (
                        <span
                          title={`Duplicate login also detected on ${session.duplicateMachine}`}
                          className="shrink-0 w-2 h-2 rounded-full"
                          style={{ backgroundColor: 'var(--status-danger-fg)' }}
                        />
                      )}
                      {session.isFrozen && (
                        <span
                          title="Screen frozen by invigilator"
                          className="shrink-0 flex"
                          style={{ color: 'var(--status-warn-fg)' }}
                        >
                          <IconLock size={12} />
                        </span>
                      )}
                    </div>
                  </button>
                </td>

                <td className="align-middle p-0 pr-2">
                  <div
                    className="font-mono-data text-[12px] font-medium truncate"
                    style={{ color: 'var(--text-primary)' }}
                    title={`${session.machineName} (${session.windowsUser})`}
                  >
                    {session.machineName}
                  </div>
                  <div
                    className="font-mono-data text-[11px] truncate"
                    style={{ color: 'var(--text-tertiary)' }}
                  >
                    {session.windowsUser}
                  </div>
                </td>

                <td className="align-middle p-0 pr-3">
                  <div
                    className="font-mono-data text-[12px] truncate"
                    style={{ color: 'var(--text-secondary)' }}
                    title={session.studentEmail}
                  >
                    {session.studentEmail}
                  </div>
                </td>

                <td className="align-middle p-0">
                  <span
                    className="text-label-caps h-[23px] px-[8px] rounded-[7px] inline-flex items-center"
                    style={{
                      backgroundColor: statusStyle.bg,
                      color: statusStyle.fg,
                    }}
                  >
                    {session.status}
                  </span>
                </td>

                <td className="align-middle p-0 pr-2">
                  <div
                    className="text-body-regular font-medium truncate"
                    style={{
                      color:
                        session.assignedFacultyEmail === 'UNASSIGNED'
                          ? 'var(--status-warn-fg)'
                          : 'var(--text-primary)',
                    }}
                    title={session.assignedFacultyEmail}
                  >
                    {session.assignedFacultyName}
                  </div>
                </td>

                <td className="align-middle p-0 pr-2">
                  <span
                    className="font-mono-data text-[12.5px]"
                    style={{ color: 'var(--text-secondary)' }}
                  >
                    {activeDuration}
                  </span>
                </td>

                <td className="align-middle p-0" style={{ paddingTop: '3px' }}>
                  <button
                    type="button"
                    onClick={() => onInspectSession(session)}
                    title={
                      session.status === 'EXITED'
                        ? 'Session closed'
                        : `Rotating Exit PIN (${secLeft}s left) — click to inspect`
                    }
                    className="btn-transition relative overflow-hidden h-[26px] px-[8px] rounded-[7px] inline-flex items-center text-label-score"
                    style={{
                      backgroundColor: pinStyle.bg,
                      color: pinStyle.fg,
                    }}
                  >
                    <span>{session.status === 'EXITED' ? '—' : totp?.formatted ?? '------'}</span>
                    {session.status !== 'EXITED' && (
                      <span
                        className="absolute left-0 bottom-0 h-[2px] opacity-60 transition-all duration-500"
                        style={{
                          width: `${Math.max(4, (secLeft / 30) * 100)}%`,
                          backgroundColor: pinStyle.fg,
                        }}
                      />
                    )}
                  </button>
                </td>

                <td className="align-middle p-0 pr-2">
                  <span
                    className="font-mono-data text-[12px]"
                    style={{ color: 'var(--text-tertiary)' }}
                  >
                    {session.signedInLabel}
                  </span>
                </td>

                <td
                  className="align-middle relative"
                  style={{ paddingRight: '18px', paddingLeft: 0 }}
                >
                  <button
                    type="button"
                    aria-label={`Actions for ${session.studentName}`}
                    aria-expanded={openMenuId === session.sessionId}
                    onClick={(e) => {
                      e.stopPropagation();
                      setOpenMenuId(
                        openMenuId === session.sessionId ? null : session.sessionId
                      );
                    }}
                    className="btn-transition w-4 h-6 inline-flex items-center justify-center rounded-[5px]"
                    style={{ color: 'var(--icon-muted)' }}
                  >
                    <IconDotsHorizontal size={16} />
                  </button>

                  {openMenuId === session.sessionId && (
                    <div
                      onClick={(e) => e.stopPropagation()}
                      className="absolute right-[18px] top-[46px] w-[204px] rounded-[12px] p-1.5 z-40"
                      style={{
                        backgroundColor: 'var(--bg-raised)',
                        border: '1px solid var(--border-strong)',
                        boxShadow: 'var(--shadow-floating)',
                      }}
                    >
                      <button
                        type="button"
                        onClick={() => {
                          setOpenMenuId(null);
                          onInspectSession(session);
                        }}
                        className="btn-transition w-full px-2.5 py-2 rounded-[8px] text-left text-body-small flex items-center gap-2 hover:bg-[var(--bg-row-hover)]"
                        style={{ color: 'var(--text-primary)' }}
                      >
                        <IconShieldAlert size={14} />
                        <span>Inspect &amp; Rotating PIN</span>
                      </button>

                      {session.status !== 'EXITED' && (
                        <>
                          <button
                            type="button"
                            onClick={() => {
                              setOpenMenuId(null);
                              onToggleFreeze(session);
                            }}
                            className="btn-transition w-full px-2.5 py-2 rounded-[8px] text-left text-body-small flex items-center gap-2 hover:bg-[var(--bg-row-hover)]"
                            style={{ color: 'var(--text-primary)' }}
                          >
                            <IconLock size={14} />
                            <span>
                              {session.isFrozen ? 'Unfreeze Screen' : 'Freeze Screen'}
                            </span>
                          </button>

                          <button
                            type="button"
                            onClick={() => {
                              setOpenMenuId(null);
                              onRequestRemoteExit(session);
                            }}
                            className="btn-transition w-full px-2.5 py-2 rounded-[8px] text-left text-body-small flex items-center gap-2 hover:bg-[var(--bg-row-hover)]"
                            style={{ color: 'var(--status-danger-fg)' }}
                          >
                            <IconPowerExit size={14} />
                            <span>Remote Exit Browser</span>
                          </button>
                        </>
                      )}
                    </div>
                  )}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}
