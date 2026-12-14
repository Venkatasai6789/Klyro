import { useEffect, useRef, useState } from 'react';
import { DEMO_ACCOUNTS, type AuthAccount, type NavSection } from '../data/mockData';
import {
  IconChevronSelector,
  IconClipboard,
  IconClose,
  IconSearch,
  IconSettings,
  IconShieldAlert,
  IconTarget,
  IconUserPlus,
  IconUsers,
} from './Icons';

interface SidebarProps {
  currentUser: AuthAccount;
  activeSection: NavSection;
  onSelectSection: (section: NavSection) => void;
  openAlertsCount: number;
  mobileOpen: boolean;
  onCloseMobile: () => void;
  searchQuery: string;
  onSearchChange: (q: string) => void;
  onSwitchAccount: (account: AuthAccount) => void;
  onSignOut: () => void;
}

export function Sidebar({
  currentUser,
  activeSection,
  onSelectSection,
  openAlertsCount,
  mobileOpen,
  onCloseMobile,
  searchQuery,
  onSearchChange,
  onSwitchAccount,
  onSignOut,
}: SidebarProps) {
  const searchInputRef = useRef<HTMLInputElement>(null);
  const [roleMenuOpen, setRoleMenuOpen] = useState(false);

  useEffect(() => {
    const handleKeyDown = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null;
      const isTyping =
        target?.tagName === 'INPUT' ||
        target?.tagName === 'TEXTAREA' ||
        target?.tagName === 'SELECT';

      if (e.key === '/' && !isTyping) {
        e.preventDefault();
        searchInputRef.current?.focus();
      } else if (e.key === 'Escape') {
        setRoleMenuOpen(false);
        if (mobileOpen) onCloseMobile();
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [mobileOpen, onCloseMobile]);

  const isSuperAdmin = currentUser.role === 'super_admin';

  const navItems: {
    id: NavSection;
    label: string;
    icon: typeof IconTarget;
    badge?: number;
    superAdminOnly?: boolean;
  }[] = [
    { id: 'sessions', label: 'Live Sessions', icon: IconTarget },
    {
      id: 'alerts',
      label: 'Security Alerts',
      icon: IconShieldAlert,
      badge: openAlertsCount > 0 ? openAlertsCount : undefined,
    },
    { id: 'faculty', label: 'Faculty Access', icon: IconUserPlus, superAdminOnly: true },
    { id: 'roster', label: 'Student Roster', icon: IconUsers, superAdminOnly: true },
    { id: 'audit', label: 'Audit Logs', icon: IconClipboard },
    { id: 'settings', label: 'Settings', icon: IconSettings },
  ];

  const visibleNavItems = navItems.filter((item) => !item.superAdminOnly || isSuperAdmin);

  return (
    <>
      {mobileOpen && (
        <div
          className="fixed inset-0 z-40 bg-black/50 md:hidden"
          onClick={onCloseMobile}
          aria-hidden="true"
        />
      )}

      <aside
        id="sidebar"
        className={`sidebar-collapsed w-[280px] shrink-0 flex flex-col justify-between min-h-dvh px-[18px] pt-[19px] pb-[18px] select-none ${
          mobileOpen ? 'active' : ''
        }`}
        style={{
          backgroundColor: 'var(--bg-sidebar)',
          borderRight: '1px solid var(--border-default)',
        }}
        aria-label="Primary navigation"
      >
        <div>
          {/* Brand Block — Clean Klyro Logo Without Box/Background */}
          <div className="relative flex items-center h-[48px] sidebar-center-tablet">
            <button
              type="button"
              onClick={() => setRoleMenuOpen((v) => !v)}
              aria-expanded={roleMenuOpen}
              aria-label="Workspace and role switcher"
              className="btn-transition w-full flex items-center gap-[12px] text-left rounded-[10px] px-1 py-1 sidebar-center-tablet hover:bg-[var(--bg-field)]/50"
            >
              <img
                src="/klyro-logo.png"
                alt="Klyro"
                width={38}
                height={38}
                className="shrink-0 object-contain"
              />
              <div className="min-w-0 flex-1 sidebar-hide-tablet">
                <div
                  className="text-heading-brand truncate"
                  style={{ color: 'var(--text-primary)' }}
                >
                  Klyro
                </div>
                <div
                  className="text-body-small truncate"
                  style={{ color: 'var(--text-tertiary)' }}
                >
                  {isSuperAdmin ? 'Super Admin' : 'Faculty Portal'}
                </div>
              </div>
              <span
                className="sidebar-hide-tablet shrink-0"
                style={{ color: 'var(--icon-muted)' }}
              >
                <IconChevronSelector size={16} />
              </span>
            </button>

            {mobileOpen && (
              <button
                type="button"
                onClick={onCloseMobile}
                aria-label="Close navigation drawer"
                className="md:hidden ml-2 p-1.5 rounded-[8px]"
                style={{ color: 'var(--icon-default)' }}
              >
                <IconClose size={16} />
              </button>
            )}

            {roleMenuOpen && (
              <div
                className="absolute left-0 top-[56px] w-[244px] rounded-[12px] p-2 z-50"
                style={{
                  backgroundColor: 'var(--bg-raised)',
                  border: '1px solid var(--border-strong)',
                  boxShadow: 'var(--shadow-floating)',
                }}
              >
                <div
                  className="px-2 py-1 text-label-caps"
                  style={{ color: 'var(--text-tertiary)' }}
                >
                  Switch Preview User
                </div>
                {DEMO_ACCOUNTS.map((acc) => {
                  const active = acc.email === currentUser.email;
                  return (
                    <button
                      key={acc.email}
                      type="button"
                      onClick={() => {
                        onSwitchAccount(acc);
                        setRoleMenuOpen(false);
                      }}
                      className="btn-transition w-full px-2.5 py-2 rounded-[8px] flex items-center justify-between text-left hover:bg-[var(--bg-row-hover)]"
                      style={{
                        backgroundColor: active ? 'var(--bg-nav-active)' : 'transparent',
                        color: 'var(--text-primary)',
                      }}
                    >
                      <div className="min-w-0">
                        <div className="text-body-medium truncate">{acc.name}</div>
                        <div
                          className="text-body-small truncate"
                          style={{ color: 'var(--text-tertiary)' }}
                        >
                          {acc.role === 'super_admin' ? 'Super Admin' : acc.department}
                        </div>
                      </div>
                      {active && (
                        <span
                          className="w-2 h-2 rounded-full shrink-0"
                          style={{ backgroundColor: 'var(--status-online-dot)' }}
                        />
                      )}
                    </button>
                  );
                })}
                <div
                  className="mt-1 pt-1"
                  style={{ borderTop: '1px solid var(--border-default)' }}
                >
                  <button
                    type="button"
                    onClick={() => {
                      setRoleMenuOpen(false);
                      onSignOut();
                    }}
                    className="btn-transition w-full px-2.5 py-1.5 rounded-[8px] text-left text-body-small"
                    style={{ color: 'var(--status-danger-fg)' }}
                  >
                    Sign out to Google Login
                  </button>
                </div>
              </div>
            )}
          </div>

          {/* Sidebar Search */}
          <div className="mt-[34px]">
            <div
              className="h-[38px] rounded-[10px] flex items-center gap-[8px] pl-[12px] pr-[8px] sidebar-rail-item"
              style={{
                backgroundColor: 'var(--bg-field)',
                border: '1px solid var(--border-default)',
              }}
            >
              <span style={{ color: 'var(--icon-muted)' }} className="shrink-0 flex">
                <IconSearch size={15} />
              </span>
              <input
                ref={searchInputRef}
                type="text"
                value={searchQuery}
                onChange={(e) => onSearchChange(e.target.value)}
                placeholder="Search…"
                aria-label="Global quick search"
                spellCheck={false}
                autoComplete="off"
                className="sidebar-hide-tablet w-full bg-transparent border-0 outline-none text-body-regular"
                style={{ color: 'var(--text-primary)' }}
              />
              <kbd
                className="sidebar-hide-tablet font-mono-data w-[24px] h-[20px] rounded-[6px] inline-flex items-center justify-center text-[11px] shrink-0"
                style={{
                  backgroundColor: 'var(--bg-raised)',
                  color: 'var(--text-tertiary)',
                  border: '1px solid var(--border-default)',
                }}
              >
                /
              </kbd>
            </div>
          </div>

          {/* Nav List */}
          <nav className="mt-[21px] flex flex-col gap-[4px]" aria-label="Portal sections">
            {visibleNavItems.map((item) => {
              const Icon = item.icon;
              const isActive = activeSection === item.id;
              return (
                <button
                  key={item.id}
                  type="button"
                  onClick={() => {
                    onSelectSection(item.id);
                    onCloseMobile();
                  }}
                  title={item.label}
                  aria-current={isActive ? 'page' : undefined}
                  className="btn-transition sidebar-rail-item w-full h-[38px] px-[12px] rounded-[10px] flex items-center gap-[9px] text-left"
                  style={{
                    backgroundColor: isActive ? 'var(--bg-nav-active)' : 'transparent',
                    boxShadow: isActive ? 'var(--shadow-raised)' : 'none',
                    border: isActive
                      ? '1px solid var(--border-default)'
                      : '1px solid transparent',
                    color: isActive ? 'var(--text-primary)' : 'var(--text-secondary)',
                  }}
                >
                  <span
                    className="shrink-0 flex"
                    style={{ color: isActive ? 'var(--icon-strong)' : 'var(--icon-default)' }}
                  >
                    <Icon size={16} />
                  </span>
                  <span className="sidebar-hide-tablet text-body-regular font-medium flex-1 truncate">
                    {item.label}
                  </span>
                  {item.badge !== undefined && (
                    <span
                      className="sidebar-hide-tablet font-mono-data px-[7px] h-[20px] rounded-[6px] inline-flex items-center justify-center text-[11.5px] font-semibold shrink-0"
                      style={{
                        backgroundColor: 'var(--status-danger-bg)',
                        color: 'var(--status-danger-fg)',
                      }}
                    >
                      {item.badge}
                    </span>
                  )}
                </button>
              );
            })}
          </nav>
        </div>

        {/* User Block */}
        <div
          className="pt-4 mt-4 flex items-center gap-[11px] pl-[2px] sidebar-center-tablet"
          style={{ borderTop: '1px solid var(--border-default)' }}
        >
          <div className="relative w-[38px] h-[38px] shrink-0">
            <div
              className="w-[38px] h-[38px] rounded-full flex items-center justify-center text-body-medium"
              style={{
                backgroundColor: 'var(--bg-field)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            >
              {currentUser.initials}
            </div>
            <span
              aria-label="Online"
              className="absolute -bottom-0.5 -right-0.5 w-[13px] h-[13px] rounded-full flex items-center justify-center"
              style={{ backgroundColor: 'var(--bg-sidebar)' }}
            >
              <span
                className="w-[9px] h-[9px] rounded-full"
                style={{ backgroundColor: 'var(--status-online-dot)' }}
              />
            </span>
          </div>
          <div className="min-w-0 flex-1 sidebar-hide-tablet">
            <div
              className="text-body-medium truncate"
              style={{ color: 'var(--text-primary)' }}
            >
              {currentUser.name}
            </div>
            <div
              className="font-mono-data text-[11.5px] truncate"
              style={{ color: 'var(--text-tertiary)' }}
            >
              {currentUser.email}
            </div>
          </div>
        </div>
      </aside>
    </>
  );
}
