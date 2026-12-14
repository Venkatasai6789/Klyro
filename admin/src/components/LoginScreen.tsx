import { DEMO_ACCOUNTS, type AuthAccount } from '../data/mockData';
import { IconGoogleColor, IconMoon, IconSun } from './Icons';

interface LoginScreenProps {
  theme: 'dark' | 'light';
  onToggleTheme: () => void;
  onLogin: (account: AuthAccount) => void;
  disabledBannerEmail?: string | null;
}

export function LoginScreen({
  theme,
  onToggleTheme,
  onLogin,
  disabledBannerEmail,
}: LoginScreenProps) {
  return (
    <div
      className="min-h-dvh flex flex-col items-center justify-center px-4 py-10 relative"
      style={{ backgroundColor: 'var(--bg-canvas)', color: 'var(--text-primary)' }}
    >
      {/* Top-right theme switcher */}
      <div className="absolute top-5 right-5">
        <button
          type="button"
          onClick={onToggleTheme}
          aria-label={theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'}
          className="btn-transition inline-flex items-center gap-2 h-9 px-3.5 rounded-[10px] text-body-small"
          style={{
            backgroundColor: 'var(--bg-raised)',
            color: 'var(--text-secondary)',
            border: '1px solid var(--border-default)',
            boxShadow: 'var(--shadow-card)',
          }}
        >
          {theme === 'dark' ? <IconSun size={15} /> : <IconMoon size={15} />}
          <span>{theme === 'dark' ? 'Light theme' : 'Dark theme'}</span>
        </button>
      </div>

      {/* Unified Centered Google Login for Super Admin & Faculty */}
      <div
        className="w-full max-w-[408px] rounded-[16px] p-8"
        style={{
          backgroundColor: 'var(--bg-raised)',
          border: '1px solid var(--border-default)',
          boxShadow: 'var(--shadow-floating)',
        }}
      >
        <div className="flex flex-col items-center text-center">
          {/* Clean Logo Only — No Background Container */}
          <img
            src="/klyro-logo.png"
            alt="Klyro"
            width={52}
            height={52}
            className="mb-4 object-contain"
          />

          <h1 className="text-heading-page mb-1" style={{ color: 'var(--text-primary)' }}>
            Klyro Control Portal
          </h1>
          <p className="text-body-regular mb-6" style={{ color: 'var(--text-secondary)' }}>
            Sign in with your institutional Google account to access your Super Admin or Faculty
            workspace.
          </p>

          {disabledBannerEmail && (
            <div
              role="alert"
              className="w-full mb-5 rounded-[10px] px-3.5 py-3 text-left text-body-small"
              style={{
                backgroundColor: 'var(--status-danger-bg)',
                color: 'var(--status-danger-fg)',
                border: '1px solid currentColor',
              }}
            >
              <strong className="block font-semibold mb-0.5">Access Disabled by Super Admin</strong>
              <span>
                <span className="font-mono-data">{disabledBannerEmail}</span> is currently
                disabled. Contact your Examination Super Admin to restore access.
              </span>
            </div>
          )}

          {/* Single Google Sign-In CTA */}
          <button
            type="button"
            onClick={() => onLogin(DEMO_ACCOUNTS[0])}
            className="btn-transition w-full h-11 rounded-[10px] flex items-center justify-center gap-3 text-body-medium"
            style={{
              backgroundColor: 'var(--bg-primary)',
              color: 'var(--text-on-primary)',
              boxShadow: 'var(--shadow-raised)',
            }}
          >
            <span className="w-6 h-6 rounded-full bg-white flex items-center justify-center shrink-0">
              <IconGoogleColor size={15} />
            </span>
            <span>Continue with Google</span>
          </button>

          <p className="text-body-small mt-3.5" style={{ color: 'var(--text-tertiary)' }}>
            Access scope &amp; student assignments resolve automatically.
          </p>
        </div>

        {/* UI Preview Switcher */}
        <div
          className="mt-7 pt-5"
          style={{ borderTop: '1px solid var(--border-default)' }}
        >
          <div
            className="text-label-caps mb-2.5 text-center"
            style={{ color: 'var(--text-tertiary)' }}
          >
            Preview Workspace As
          </div>
          <div className="grid grid-cols-1 gap-2">
            {DEMO_ACCOUNTS.map((acc) => (
              <button
                key={acc.email}
                type="button"
                onClick={() => onLogin(acc)}
                className="btn-transition w-full px-3.5 py-2.5 rounded-[10px] flex items-center justify-between text-left hover:bg-[var(--bg-row-hover)]"
                style={{
                  backgroundColor: 'var(--bg-canvas)',
                  border: '1px solid var(--border-default)',
                  color: 'var(--text-primary)',
                }}
              >
                <div className="min-w-0">
                  <div className="text-body-medium truncate">{acc.name}</div>
                  <div
                    className="font-mono-data text-[11.5px] truncate"
                    style={{ color: 'var(--text-tertiary)' }}
                  >
                    {acc.email}
                  </div>
                </div>
                <span
                  className="text-label-caps px-2 py-0.5 rounded-[6px] shrink-0"
                  style={{
                    backgroundColor:
                      acc.role === 'super_admin'
                        ? 'var(--status-success-bg)'
                        : 'var(--bg-field-canvas)',
                    color:
                      acc.role === 'super_admin'
                        ? 'var(--status-success-fg)'
                        : 'var(--text-secondary)',
                  }}
                >
                  {acc.role === 'super_admin' ? 'Super Admin' : 'Faculty'}
                </span>
              </button>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}
