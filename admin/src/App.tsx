import { useEffect, useMemo, useState } from 'react';
import {
  INITIAL_AUDIT_LOGS,
  INITIAL_FACULTIES,
  INITIAL_INCIDENTS,
  INITIAL_SESSIONS,
  type AuditLogEntry,
  type AuthAccount,
  type FacultyRecord,
  type NavSection,
  type SecurityIncidentRecord,
  type StudentSessionRecord,
} from './data/mockData';
import { formatDuration, generateTotpCode } from './lib/totp';
import {
  IconBell,
  IconDownloadCloud,
  IconFilter,
  IconGrid,
  IconInfo,
  IconList,
  IconMenu,
  IconMoon,
  IconPlus,
  IconPowerExit,
  IconSearch,
  IconSliders,
  IconSortVertical,
  IconSun,
  IconUploadCloud,
} from './components/Icons';
import { KpiStrip, type KpiCardData } from './components/KpiStrip';
import { LoginScreen } from './components/LoginScreen';
import {
  AddFacultyModal,
  AssignStudentModal,
  EvidenceDrawer,
  RemoteExitModal,
  SessionInspectorDrawer,
} from './components/SessionDrawerAndModals';
import {
  AuditLogsView,
  FacultyAccessView,
  SecurityAlertsView,
  SettingsView,
  StudentRosterView,
} from './components/SecondaryViews';
import { SessionsTable } from './components/SessionsTable';
import { Sidebar } from './components/Sidebar';

type SessionTab = 'all' | 'active' | 'restricted' | 'offline' | 'duplicate' | 'unassigned';

export function App() {
  const [theme, setTheme] = useState<'dark' | 'light'>('dark');
  const [currentUser, setCurrentUser] = useState<AuthAccount | null>(null);
  const [disabledBannerEmail, setDisabledBannerEmail] = useState<string | null>(null);
  const [activeSection, setActiveSection] = useState<NavSection>('sessions');
  const [mobileNavOpen, setMobileNavOpen] = useState(false);

  // Domain state (UI preview state ready for Firestore/RTDB hydration)
  const [faculties, setFaculties] = useState<FacultyRecord[]>(INITIAL_FACULTIES);
  const [sessions, setSessions] = useState<StudentSessionRecord[]>(INITIAL_SESSIONS);
  const [incidents, setIncidents] = useState<SecurityIncidentRecord[]>(INITIAL_INCIDENTS);
  const [auditLogs, setAuditLogs] = useState<AuditLogEntry[]>(INITIAL_AUDIT_LOGS);

  // Table & toolbar state
  const [activeTab, setActiveTab] = useState<SessionTab>('all');
  const [searchQuery, setSearchQuery] = useState('');
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set());
  const [viewMode, setViewMode] = useState<'list' | 'grid'>('list');
  const [sortByDurationDesc, setSortByDurationDesc] = useState(true);
  const [facultyFilter, setFacultyFilter] = useState<string>('ALL');

  // Modals, drawers & live clock
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [totpMap, setTotpMap] = useState<
    Record<string, { code: string; formatted: string; secondsRemaining: number }>
  >({});
  const [inspectedSessionId, setInspectedSessionId] = useState<string | null>(null);
  const [inspectedIncidentId, setInspectedIncidentId] = useState<string | null>(null);
  const [remoteExitTargets, setRemoteExitTargets] = useState<StudentSessionRecord[]>([]);
  const [addFacultyOpen, setAddFacultyOpen] = useState(false);
  const [assignStudentOpen, setAssignStudentOpen] = useState(false);
  const [assignDefaultFaculty, setAssignDefaultFaculty] = useState<string | null>(null);
  const [toastMessage, setToastMessage] = useState<string | null>(null);

  // Sync theme attribute on <html>
  useEffect(() => {
    const root = document.documentElement;
    if (theme === 'dark') {
      root.classList.add('dark');
    } else {
      root.classList.remove('dark');
    }
    const meta = document.querySelector('meta[name="theme-color"]');
    if (meta) {
      meta.setAttribute('content', theme === 'dark' ? '#090B10' : '#F5F5F3');
    }
  }, [theme]);

  // 1-second ticker for live active durations + RFC 6238 rotating 6-digit Exit PINs
  useEffect(() => {
    let cancelled = false;
    const tick = async () => {
      const ts = Date.now();
      if (cancelled) return;
      setNowMs(ts);

      const entries = await Promise.all(
        sessions.map(async (s) => {
          const code = await generateTotpCode(s.totpSecret, ts);
          return [s.sessionId, code] as const;
        })
      );
      if (!cancelled) {
        setTotpMap(Object.fromEntries(entries));
      }
    };

    tick();
    const timer = setInterval(tick, 1000);
    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, [sessions]);

  const showToast = (msg: string) => {
    setToastMessage(msg);
    setTimeout(() => {
      setToastMessage((prev) => (prev === msg ? null : prev));
    }, 3200);
  };

  const handleLogin = (account: AuthAccount) => {
    if (account.role === 'faculty') {
      const fac = faculties.find((f) => f.email === account.email);
      if (fac && !fac.enabled) {
        setDisabledBannerEmail(account.email);
        return;
      }
    }
    setDisabledBannerEmail(null);
    setCurrentUser(account);
    setActiveSection('sessions');
    setActiveTab('all');
    setSelectedIds(new Set());
  };

  // Enforce Super Admin's instant Faculty Disable toggle immediately
  useEffect(() => {
    if (!currentUser || currentUser.role !== 'faculty') return;
    const fac = faculties.find((f) => f.email === currentUser.email);
    if (fac && !fac.enabled) {
      setDisabledBannerEmail(currentUser.email);
      setCurrentUser(null);
    }
  }, [faculties, currentUser]);

  const isSuperAdmin = currentUser?.role === 'super_admin';

  // Scoped data isolation: Faculty sees ONLY their assigned students & incidents
  const scopedSessions = useMemo(() => {
    if (!currentUser) return [];
    if (isSuperAdmin) return sessions;
    return sessions.filter((s) => s.assignedFacultyEmail === currentUser.email);
  }, [sessions, currentUser, isSuperAdmin]);

  const scopedIncidents = useMemo(() => {
    if (!currentUser) return [];
    if (isSuperAdmin) return incidents;
    return incidents.filter((i) => i.assignedFacultyEmail === currentUser.email);
  }, [incidents, currentUser, isSuperAdmin]);

  const openAlertsCount = useMemo(
    () => scopedIncidents.filter((i) => i.reviewStatus === 'PENDING_REVIEW').length,
    [scopedIncidents]
  );

  // Filtered + sorted rows for the Live Sessions table
  const filteredSessions = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    return scopedSessions
      .filter((s) => {
        if (isSuperAdmin && facultyFilter !== 'ALL' && s.assignedFacultyEmail !== facultyFilter) {
          return false;
        }
        if (activeTab === 'active' && s.status !== 'ACTIVE') return false;
        if (activeTab === 'restricted' && s.status !== 'RESTRICTED') return false;
        if (activeTab === 'offline' && s.status !== 'OFFLINE') return false;
        if (activeTab === 'duplicate' && !s.duplicateMachine) return false;
        if (activeTab === 'unassigned' && s.assignedFacultyEmail !== 'UNASSIGNED') return false;
        if (!q) return true;
        return (
          s.studentName.toLowerCase().includes(q) ||
          s.studentEmail.toLowerCase().includes(q) ||
          s.machineName.toLowerCase().includes(q) ||
          s.windowsUser.toLowerCase().includes(q) ||
          s.assignedFacultyName.toLowerCase().includes(q)
        );
      })
      .sort((a, b) =>
        sortByDurationDesc ? a.startedAtMs - b.startedAtMs : b.startedAtMs - a.startedAtMs
      );
  }, [
    scopedSessions,
    isSuperAdmin,
    facultyFilter,
    activeTab,
    searchQuery,
    sortByDurationDesc,
  ]);

  // Dynamic KPI strip matching reference card layout + 4 unique sparklines
  const kpiCards: KpiCardData[] = useMemo(() => {
    const totalSignedIn = scopedSessions.filter((s) => s.status !== 'EXITED').length;
    const activeCount = scopedSessions.filter((s) => s.status === 'ACTIVE').length;
    const live = scopedSessions.filter((s) => s.status !== 'EXITED');
    const avgMs =
      live.length > 0
        ? live.reduce((acc, s) => acc + Math.max(0, nowMs - s.startedAtMs), 0) / live.length
        : 0;
    const avgLabel = live.length > 0 ? formatDuration(nowMs - avgMs, nowMs) : '0m';

    return [
      {
        id: 'signed-in',
        label: 'Signed-In Students',
        value: String(totalSignedIn),
        chipText: 'Live',
        trend: 'up',
        sparklinePoints: '2,28 16,24 28,26 42,16 56,19 70,8 80,5',
        areaPath: 'M2,28 L16,24 L28,26 L42,16 L56,19 L70,8 L80,5 L80,34 L2,34 Z',
      },
      {
        id: 'active-exams',
        label: 'Active Sessions',
        value: String(activeCount),
        chipText: `${Math.round((activeCount / Math.max(1, totalSignedIn)) * 100)}%`,
        trend: 'up',
        sparklinePoints: '2,30 14,22 30,24 44,14 58,15 68,10 80,6',
        areaPath: 'M2,30 L14,22 L30,24 L44,14 L58,15 L68,10 L80,6 L80,34 L2,34 Z',
      },
      {
        id: 'avg-active',
        label: 'Avg Active Time',
        value: avgLabel,
        chipText: 'Sync',
        trend: 'up',
        sparklinePoints: '2,25 18,23 32,18 46,20 60,12 72,10 80,4',
        areaPath: 'M2,25 L18,23 L32,18 L46,20 L60,12 L72,10 L80,4 L80,34 L2,34 Z',
      },
      {
        id: 'open-alerts',
        label: 'Open Alerts',
        value: String(openAlertsCount),
        chipText: openAlertsCount > 0 ? 'Action' : 'Clear',
        trend: openAlertsCount > 0 ? 'down' : 'up',
        sparklinePoints: '2,7 16,10 30,8 44,18 58,16 70,26 80,29',
        areaPath: 'M2,7 L16,10 L30,8 L44,18 L58,16 L70,26 L80,29 L80,34 L2,34 Z',
      },
    ];
  }, [scopedSessions, openAlertsCount, nowMs]);

  const appendAudit = (
    action: AuditLogEntry['action'],
    target: string,
    details: string
  ) => {
    if (!currentUser) return;
    const entry: AuditLogEntry = {
      id: `LOG-${Math.floor(100 + Math.random() * 900)}`,
      timestampLabel: new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
      actorName: currentUser.name,
      actorEmail: currentUser.email,
      actorRole: currentUser.role,
      action,
      target,
      details,
    };
    setAuditLogs((prev) => [entry, ...prev]);
  };

  const handleConfirmRemoteExit = (targets: StudentSessionRecord[]) => {
    const targetIds = new Set(targets.map((t) => t.sessionId));
    setSessions((prev) =>
      prev.map((s) => (targetIds.has(s.sessionId) ? { ...s, status: 'EXITED', isFrozen: false } : s))
    );
    setSelectedIds((prev) => {
      const next = new Set(prev);
      targetIds.forEach((id) => next.delete(id));
      return next;
    });
    setRemoteExitTargets([]);
    setInspectedSessionId(null);

    if (targets.length === 1) {
      appendAudit(
        'REMOTE_EXIT',
        `${targets[0].studentName} (${targets[0].machineName})`,
        'Remote browser exit completed via RTDB SSE stream.'
      );
      showToast(`Remotely exited ${targets[0].studentName} (${targets[0].machineName}).`);
    } else {
      appendAudit(
        'REMOTE_EXIT',
        `${targets.length} Student Sessions`,
        'Bulk remote browser exit triggered by invigilator.'
      );
      showToast(`Remotely exited ${targets.length} browser sessions.`);
    }
  };

  const handleToggleFreeze = (session: StudentSessionRecord) => {
    const nextFrozen = !session.isFrozen;
    setSessions((prev) =>
      prev.map((s) => (s.sessionId === session.sessionId ? { ...s, isFrozen: nextFrozen } : s))
    );
    appendAudit(
      'SCREEN_FROZEN',
      `${session.studentName} (${session.machineName})`,
      nextFrozen ? 'Froze exam screen remotely.' : 'Unfroze exam screen remotely.'
    );
    showToast(
      nextFrozen
        ? `Screen frozen on ${session.machineName}.`
        : `Screen unfrozen on ${session.machineName}.`
    );
  };

  const handleReassignFaculty = (sessionId: string, facultyEmail: string) => {
    const facName =
      facultyEmail === 'UNASSIGNED'
        ? 'Unassigned'
        : faculties.find((f) => f.email === facultyEmail)?.name ?? facultyEmail;

    setSessions((prev) =>
      prev.map((s) =>
        s.sessionId === sessionId
          ? { ...s, assignedFacultyEmail: facultyEmail, assignedFacultyName: facName }
          : s
      )
    );
    setIncidents((prev) =>
      prev.map((i) =>
        i.sessionId === sessionId ? { ...i, assignedFacultyEmail: facultyEmail } : i
      )
    );
    appendAudit(
      'STUDENT_ASSIGNED',
      sessionId,
      `Reassigned student session to ${facName} (${facultyEmail}).`
    );
    showToast(`Reassigned to ${facName}.`);
  };

  const handleToggleFacultyAccess = (email: string) => {
    setFaculties((prev) =>
      prev.map((f) => {
        if (f.email !== email) return f;
        const nextEnabled = !f.enabled;
        appendAudit(
          'FACULTY_TOGGLED',
          `${f.name} (${f.email})`,
          nextEnabled
            ? 'Super Admin enabled faculty access.'
            : 'Super Admin disabled faculty access.'
        );
        showToast(`${f.name} is now ${nextEnabled ? 'Enabled' : 'Disabled'}.`);
        return { ...f, enabled: nextEnabled };
      })
    );
  };

  const handleAddFaculty = (name: string, email: string, department: string) => {
    if (faculties.some((f) => f.email === email)) {
      showToast(`Faculty ${email} already exists.`);
      return;
    }
    setFaculties((prev) => [
      ...prev,
      {
        name,
        email,
        department,
        enabled: true,
        addedAt: 'Just now',
      },
    ]);
    appendAudit('FACULTY_TOGGLED', `${name} (${email})`, 'Added new faculty Gmail ID.');
    showToast(`Added faculty ${name}.`);
  };

  const handleAssignNewStudent = (
    studentName: string,
    studentEmail: string,
    facultyEmail: string
  ) => {
    const facName = faculties.find((f) => f.email === facultyEmail)?.name ?? facultyEmail;
    const newSession: StudentSessionRecord = {
      sessionId: `ses-${Math.floor(200 + Math.random() * 800)}`,
      studentName,
      studentEmail,
      machineName: 'AWAITING-LOGIN',
      windowsUser: 'roster_entry',
      assignedFacultyEmail: facultyEmail,
      assignedFacultyName: facName,
      status: 'ACTIVE',
      examTitle: 'CS301 Mid-Term Coding',
      wifiSignal: 90,
      networkState: 'ONLINE',
      totpSecret: 'JBSWY3DPEHPK3PXP',
      startedAtMs: Date.now(),
      signedInLabel: 'Just now',
    };
    setSessions((prev) => [newSession, ...prev]);
    appendAudit(
      'STUDENT_ASSIGNED',
      `${studentName} (${studentEmail})`,
      `Assigned under ${facName}.`
    );
    showToast(`Assigned ${studentName} to ${facName}.`);
  };

  const handleAuthorizeRecheck = (inc: SecurityIncidentRecord) => {
    setIncidents((prev) =>
      prev.map((item) =>
        item.incidentId === inc.incidentId
          ? { ...item, reviewStatus: 'APPROVED_RECHECK' }
          : item
      )
    );
    setSessions((prev) =>
      prev.map((s) =>
        s.sessionId === inc.sessionId ? { ...s, status: 'ACTIVE' } : s
      )
    );
    appendAudit(
      'RECHECK_AUTHORIZED',
      `${inc.studentName} (${inc.incidentId})`,
      'Authorized environment recheck after inspecting Firestore screenshot.'
    );
    showToast(`Authorized recheck for ${inc.studentName}.`);
  };

  const handleExportCsv = () => {
    const header = [
      'Student Name',
      'Gmail',
      'Computer Name',
      'Windows User',
      'Status',
      'Assigned Faculty',
      'Active Duration',
      'Signed In',
    ];
    const rows = filteredSessions.map((s) => [
      s.studentName,
      s.studentEmail,
      s.machineName,
      s.windowsUser,
      s.status,
      s.assignedFacultyName,
      s.status === 'EXITED' ? 'Ended' : formatDuration(s.startedAtMs, nowMs),
      s.signedInLabel,
    ]);
    const csv = [header, ...rows]
      .map((r) => r.map((v) => `"${String(v).replace(/"/g, '""')}"`).join(','))
      .join('\n');
    const blob = new Blob([csv], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `klyro-sessions-${new Date().toISOString().slice(0, 10)}.csv`;
    a.click();
    URL.revokeObjectURL(url);
    showToast('Exported session report CSV.');
  };

  if (!currentUser) {
    return (
      <LoginScreen
        theme={theme}
        onToggleTheme={() => setTheme((t) => (t === 'dark' ? 'light' : 'dark'))}
        onLogin={handleLogin}
        disabledBannerEmail={disabledBannerEmail}
      />
    );
  }

  const pageTitleMap: Record<NavSection, string> = {
    sessions: 'Live Sessions',
    alerts: 'Security Alerts',
    faculty: 'Faculty Access',
    roster: 'Student Roster',
    audit: 'Audit Logs',
    settings: 'Settings',
  };

  const tabs: { id: SessionTab; label: string; count?: number; superAdminOnly?: boolean }[] = [
    { id: 'all', label: 'All', count: scopedSessions.length },
    { id: 'active', label: 'Active' },
    { id: 'restricted', label: 'Restricted' },
    { id: 'offline', label: 'Offline' },
    { id: 'duplicate', label: 'Duplicate' },
    { id: 'unassigned', label: 'Unassigned', superAdminOnly: true },
  ];

  const visibleTabs = tabs.filter((t) => !t.superAdminOnly || isSuperAdmin);
  const inspectedSession =
    sessions.find((s) => s.sessionId === inspectedSessionId) ?? null;
  const inspectedIncident =
    incidents.find((i) => i.incidentId === inspectedIncidentId) ?? null;

  const liveSelectedSessions = filteredSessions.filter(
    (s) => selectedIds.has(s.sessionId) && s.status !== 'EXITED'
  );
  const liveAllScopedSessions = scopedSessions.filter((s) => s.status !== 'EXITED');

  return (
    <div
      className="flex min-h-dvh w-full"
      style={{ backgroundColor: 'var(--bg-canvas)', color: 'var(--text-primary)' }}
    >
      <Sidebar
        currentUser={currentUser}
        activeSection={activeSection}
        onSelectSection={setActiveSection}
        openAlertsCount={openAlertsCount}
        mobileOpen={mobileNavOpen}
        onCloseMobile={() => setMobileNavOpen(false)}
        searchQuery={searchQuery}
        onSearchChange={setSearchQuery}
        onSwitchAccount={(acc) => {
          handleLogin(acc);
          showToast(`Switched preview to ${acc.name}.`);
        }}
        onSignOut={() => {
          setCurrentUser(null);
          setDisabledBannerEmail(null);
        }}
      />

      {/* Main Column (1160px at 1440px viewport, zero-gap vertical stack) */}
      <main className="flex-1 min-w-0 flex flex-col">
        {/* 1. Header (67px, bottom hairline) */}
        <header
          className="h-[67px] px-[18px] flex items-center gap-3 shrink-0"
          style={{ borderBottom: '1px solid var(--border-default)' }}
        >
          <button
            type="button"
            onClick={() => setMobileNavOpen(true)}
            aria-label="Open navigation menu"
            aria-expanded={mobileNavOpen}
            className="btn-transition md:hidden p-1.5 rounded-[8px]"
            style={{ color: 'var(--icon-default)' }}
          >
            <IconMenu size={18} />
          </button>

          <div className="flex items-baseline gap-2.5 min-w-0">
            <h1 className="text-heading-page truncate" style={{ color: 'var(--text-primary)' }}>
              {pageTitleMap[activeSection]}
            </h1>
            {!isSuperAdmin && (
              <span
                className="hidden sm:inline-block text-body-small truncate"
                style={{ color: 'var(--text-tertiary)' }}
              >
                {currentUser.department} · Scoped View
              </span>
            )}
          </div>

          <div className="flex-1 min-w-0" />

          {/* Right utility icons (22px spacing) + primary CTA */}
          <div className="flex items-center gap-[16px] shrink-0">
            <div className="hidden sm:flex items-center gap-[22px]">
              <button
                type="button"
                onClick={() => setTheme((t) => (t === 'dark' ? 'light' : 'dark'))}
                aria-label={theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'}
                title={theme === 'dark' ? 'Switch to Light Theme' : 'Switch to Dark Theme'}
                className="btn-transition p-1 rounded-[6px]"
                style={{ color: 'var(--icon-default)' }}
              >
                {theme === 'dark' ? <IconSun size={16} /> : <IconMoon size={16} />}
              </button>

              <button
                type="button"
                onClick={() => setActiveSection('settings')}
                aria-label="System security policy info"
                className="btn-transition p-1 rounded-[6px]"
                style={{ color: 'var(--icon-default)' }}
              >
                <IconInfo size={16} />
              </button>

              <button
                type="button"
                onClick={() => setActiveSection('alerts')}
                aria-label="Open security alerts"
                className="btn-transition relative p-1 rounded-[6px]"
                style={{ color: 'var(--icon-default)' }}
              >
                <IconBell size={16} />
                {openAlertsCount > 0 && (
                  <span
                    className="absolute top-0.5 right-0.5 w-2 h-2 rounded-full"
                    style={{ backgroundColor: 'var(--status-danger-fg)' }}
                  />
                )}
              </button>
            </div>

            {activeSection === 'sessions' && (
              <button
                type="button"
                disabled={
                  (liveSelectedSessions.length === 0 && liveAllScopedSessions.length === 0)
                }
                onClick={() =>
                  setRemoteExitTargets(
                    liveSelectedSessions.length > 0
                      ? liveSelectedSessions
                      : liveAllScopedSessions
                  )
                }
                className="btn-transition h-[38px] px-[12px] rounded-[10px] inline-flex items-center gap-[8px] text-body-regular font-medium disabled:opacity-45"
                style={{
                  backgroundColor: 'var(--bg-primary)',
                  color: 'var(--text-on-primary)',
                }}
              >
                <IconPowerExit size={15} />
                <span>
                  {liveSelectedSessions.length > 0
                    ? `Exit (${liveSelectedSessions.length})`
                    : 'Exit All'}
                </span>
              </button>
            )}
          </div>
        </header>

        {/* Live Sessions Primary Workspace */}
        {activeSection === 'sessions' && (
          <>
            {/* 2. KPI Strip (112px, bottom hairline) */}
            <KpiStrip cards={kpiCards} />

            {/* 3. Tabs Row (55px, bottom hairline, no-wrap scrollable on narrow) */}
            <div
              className="no-scrollbar h-[55px] px-[20px] flex items-stretch overflow-x-auto shrink-0"
              style={{ borderBottom: '1px solid var(--border-default)' }}
              role="tablist"
              aria-label="Filter student sessions"
            >
              {visibleTabs.map((tab) => {
                const isActive = activeTab === tab.id;
                return (
                  <button
                    key={tab.id}
                    type="button"
                    role="tab"
                    aria-selected={isActive}
                    onClick={() => setActiveTab(tab.id)}
                    className="btn-transition relative h-full px-[16px] inline-flex items-center gap-[6px] text-label-tab shrink-0"
                    style={{
                      color: isActive ? 'var(--text-primary)' : 'var(--text-secondary)',
                    }}
                  >
                    <span>{tab.label}</span>
                    {tab.count !== undefined && (
                      <span
                        className="h-[26px] px-[8px] rounded-[7px] inline-flex items-center justify-center text-label-score"
                        style={{
                          backgroundColor: 'var(--bg-field-canvas)',
                          color: 'var(--text-secondary)',
                        }}
                      >
                        {tab.count}
                      </span>
                    )}
                    {isActive && (
                      <span
                        className="absolute bottom-0 left-0 right-0 h-[2px]"
                        style={{ backgroundColor: 'var(--bg-primary)' }}
                      />
                    )}
                  </button>
                );
              })}
            </div>

            {/* 4. Toolbar (93px, 29px top / 26px bottom padding, no hairline) */}
            <div className="min-h-[93px] px-[18px] pt-[29px] pb-[26px] flex flex-wrap items-center gap-3 shrink-0">
              <div className="flex items-center gap-[22px] min-w-0">
                <div
                  className="w-[240px] sm:w-[283px] h-[38px] rounded-[10px] flex items-center gap-[8px] pl-[9px] pr-[12px]"
                  style={{ backgroundColor: 'var(--bg-field-canvas)' }}
                >
                  <span style={{ color: 'var(--icon-muted)' }} className="shrink-0 flex">
                    <IconSearch size={16} />
                  </span>
                  <input
                    type="text"
                    value={searchQuery}
                    onChange={(e) => setSearchQuery(e.target.value)}
                    placeholder="Search student, PC, Gmail…"
                    aria-label="Filter sessions table"
                    spellCheck={false}
                    autoComplete="off"
                    className="w-full bg-transparent border-0 outline-none text-body-regular"
                    style={{ color: 'var(--text-primary)' }}
                  />
                </div>

                <div className="toolbar-icon-group hidden sm:flex items-center gap-[42px]">
                  {isSuperAdmin && (
                    <div className="relative flex items-center gap-1.5">
                      <IconFilter size={16} style={{ color: 'var(--icon-default)' }} />
                      <select
                        aria-label="Filter by assigned faculty"
                        value={facultyFilter}
                        onChange={(e) => setFacultyFilter(e.target.value)}
                        className="bg-transparent text-body-small outline-none cursor-pointer"
                        style={{ color: 'var(--text-secondary)' }}
                      >
                        <option value="ALL">All Faculty</option>
                        {faculties.map((f) => (
                          <option key={f.email} value={f.email}>
                            {f.name}
                          </option>
                        ))}
                      </select>
                    </div>
                  )}

                  <button
                    type="button"
                    onClick={() => setSortByDurationDesc((v) => !v)}
                    aria-label="Toggle duration sort order"
                    title="Sort by Active Duration"
                    className="btn-transition p-1 rounded-[6px]"
                    style={{ color: 'var(--icon-default)' }}
                  >
                    <IconSortVertical size={16} />
                  </button>

                  <button
                    type="button"
                    onClick={() => setTheme((t) => (t === 'dark' ? 'light' : 'dark'))}
                    aria-label="Toggle theme contrast"
                    title="Toggle Dark / Light Theme"
                    className="btn-transition p-1 rounded-[6px]"
                    style={{ color: 'var(--icon-default)' }}
                  >
                    <IconSliders size={16} />
                  </button>
                </div>
              </div>

              <div className="flex-1 min-w-0" />

              <div className="flex items-center gap-[24px] shrink-0">
                <div className="toolbar-view-group hidden sm:flex items-center gap-[36px]">
                  <button
                    type="button"
                    onClick={() => setViewMode('list')}
                    aria-label="List view"
                    aria-pressed={viewMode === 'list'}
                    className="btn-transition p-1 rounded-[6px]"
                    style={{
                      color:
                        viewMode === 'list' ? 'var(--icon-strong)' : 'var(--icon-default)',
                    }}
                  >
                    <IconList size={16} />
                  </button>
                  <button
                    type="button"
                    onClick={() => setViewMode('grid')}
                    aria-label="Grid card view"
                    aria-pressed={viewMode === 'grid'}
                    className="btn-transition p-1 rounded-[6px]"
                    style={{
                      color:
                        viewMode === 'grid' ? 'var(--icon-strong)' : 'var(--icon-default)',
                    }}
                  >
                    <IconGrid size={16} />
                  </button>
                </div>

                <div className="flex items-center gap-[12px]">
                  {isSuperAdmin && (
                    <button
                      type="button"
                      onClick={() => setActiveSection('roster')}
                      className="btn-transition h-[36px] pl-[8px] pr-[12px] rounded-[10px] inline-flex items-center gap-[8px] text-body-regular"
                      style={{
                        backgroundColor: 'var(--bg-field-canvas)',
                        color: 'var(--text-secondary)',
                      }}
                    >
                      <IconUploadCloud size={16} />
                      <span>Import</span>
                    </button>
                  )}

                  <button
                    type="button"
                    onClick={handleExportCsv}
                    className="btn-transition h-[36px] pl-[8px] pr-[12px] rounded-[10px] inline-flex items-center gap-[8px] text-body-regular"
                    style={{
                      backgroundColor: 'var(--bg-field-canvas)',
                      color: 'var(--text-secondary)',
                    }}
                  >
                    <IconDownloadCloud size={16} />
                    <span>Export</span>
                  </button>

                  {isSuperAdmin && (
                    <button
                      type="button"
                      onClick={() => {
                        setAssignDefaultFaculty(null);
                        setAssignStudentOpen(true);
                      }}
                      className="btn-transition h-[36px] px-[12px] rounded-[10px] inline-flex items-center gap-[8px] text-body-regular font-medium"
                      style={{
                        backgroundColor: 'var(--bg-primary)',
                        color: 'var(--text-on-primary)',
                      }}
                    >
                      <IconPlus size={16} />
                      <span>Add student</span>
                    </button>
                  )}
                </div>
              </div>
            </div>

            {/* 5. 10-Column Precision Table / Grid View */}
            <SessionsTable
              sessions={filteredSessions}
              selectedIds={selectedIds}
              onToggleSelectAll={() => {
                if (
                  filteredSessions.length > 0 &&
                  filteredSessions.every((s) => selectedIds.has(s.sessionId))
                ) {
                  setSelectedIds(new Set());
                } else {
                  setSelectedIds(new Set(filteredSessions.map((s) => s.sessionId)));
                }
              }}
              onToggleRow={(id) => {
                setSelectedIds((prev) => {
                  const next = new Set(prev);
                  if (next.has(id)) next.delete(id);
                  else next.add(id);
                  return next;
                });
              }}
              totpMap={totpMap}
              nowMs={nowMs}
              viewMode={viewMode}
              onInspectSession={(s) => setInspectedSessionId(s.sessionId)}
              onRequestRemoteExit={(s) => setRemoteExitTargets([s])}
              onToggleFreeze={handleToggleFreeze}
            />
          </>
        )}

        {activeSection === 'alerts' && (
          <SecurityAlertsView
            incidents={scopedIncidents}
            onAuthorizeRecheck={handleAuthorizeRecheck}
            onRemoteExitFromIncident={(inc) => {
              const target = sessions.find((s) => s.sessionId === inc.sessionId);
              if (target) setRemoteExitTargets([target]);
            }}
            onOpenSession={(sessionId) => setInspectedSessionId(sessionId)}
          />
        )}

        {activeSection === 'faculty' && isSuperAdmin && (
          <FacultyAccessView
            faculties={faculties}
            sessions={sessions}
            onToggleFaculty={handleToggleFacultyAccess}
            onOpenAddFaculty={() => setAddFacultyOpen(true)}
            onOpenAssignToFaculty={(facEmail) => {
              setAssignDefaultFaculty(facEmail);
              setAssignStudentOpen(true);
            }}
            onReassignStudent={handleReassignFaculty}
          />
        )}

        {activeSection === 'roster' && isSuperAdmin && (
          <StudentRosterView
            sessions={sessions}
            faculties={faculties}
            onReassignFaculty={handleReassignFaculty}
            onOpenAssignModal={() => {
              setAssignDefaultFaculty(null);
              setAssignStudentOpen(true);
            }}
          />
        )}

        {activeSection === 'audit' && <AuditLogsView logs={auditLogs} />}

        {activeSection === 'settings' && (
          <SettingsView
            theme={theme}
            onSetTheme={setTheme}
            currentUser={currentUser}
            onSignOut={() => setCurrentUser(null)}
          />
        )}
      </main>

      {/* Interactive Drawers & Modals */}
      <SessionInspectorDrawer
        session={inspectedSession}
        totp={inspectedSession ? totpMap[inspectedSession.sessionId] : undefined}
        nowMs={nowMs}
        isSuperAdmin={Boolean(isSuperAdmin)}
        faculties={faculties}
        onClose={() => setInspectedSessionId(null)}
        onRemoteExit={(s) => setRemoteExitTargets([s])}
        onToggleFreeze={handleToggleFreeze}
        onReassignFaculty={handleReassignFaculty}
      />

      <RemoteExitModal
        targets={remoteExitTargets}
        onClose={() => setRemoteExitTargets([])}
        onConfirmExit={handleConfirmRemoteExit}
      />

      <EvidenceDrawer
        incident={inspectedIncident}
        onClose={() => setInspectedIncidentId(null)}
        onAuthorizeRecheck={handleAuthorizeRecheck}
        onRemoteExitFromIncident={(inc) => {
          const target = sessions.find((s) => s.sessionId === inc.sessionId);
          setInspectedIncidentId(null);
          if (target) setRemoteExitTargets([target]);
        }}
      />

      <AddFacultyModal
        open={addFacultyOpen}
        onClose={() => setAddFacultyOpen(false)}
        onAdd={handleAddFaculty}
      />

      <AssignStudentModal
        open={assignStudentOpen}
        faculties={faculties}
        defaultFacultyEmail={assignDefaultFaculty}
        onClose={() => {
          setAssignStudentOpen(false);
          setAssignDefaultFaculty(null);
        }}
        onAssign={handleAssignNewStudent}
      />

      {/* Accessible Live Status Toast */}
      {toastMessage && (
        <div
          role="status"
          aria-live="polite"
          className="fixed bottom-5 right-5 z-50 px-4 py-2.5 rounded-[10px] text-body-small font-medium"
          style={{
            backgroundColor: 'var(--bg-raised)',
            color: 'var(--text-primary)',
            border: '1px solid var(--border-strong)',
            boxShadow: 'var(--shadow-floating)',
          }}
        >
          {toastMessage}
        </div>
      )}
    </div>
  );
}

export default App;
