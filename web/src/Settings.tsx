import { useLayout, type Layout } from './layout';
import { useNow } from './sessionBoard';
import { useSettings } from './settingsApi';
import { findAccount, settingsRoute, type Settings } from './settingsModel';
import { SettingsHome } from './SettingsHome';
import { AccountPage } from './AccountPage';
import { PickRepos } from './PickRepos';
import { WatchedRepoPage } from './WatchedRepoPage';
import './settings.css';

/** What every Settings page is given. */
export interface SettingsPageProps {
  settings: Settings;
  now: Date;
  layout: Layout;
}

/**
 * Settings, from Design's round 3 boards: the home page at /settings (opened at a section by /settings/accounts
 * or /settings/watched-repos), an account at ?account=<id>, Pick repos at ?pick, a watched repo at ?repo=<repo>.
 */
export function SettingsPage({ section }: { section?: string }) {
  const { settings, failed } = useSettings();
  const layout = useLayout();
  const now = useNow(30_000);

  if (!settings) {
    return (
      <p className="set-loading" role={failed ? 'alert' : undefined}>
        {failed ? 'Wren couldn’t read Settings. It tries again when you reload.' : 'Reading Settings…'}
      </p>
    );
  }

  const props = { settings, now, layout };
  const route = settingsRoute(window.location.search);
  if (route.page === 'account') {
    const account = findAccount(settings, route.id);
    if (account) return <AccountPage {...props} account={account} />;
  }
  if (route.page === 'pick') return <PickRepos {...props} />;
  if (route.page === 'repo') {
    const repo = settings.watched.find((watched) => watched.repo === route.repo);
    if (repo) return <WatchedRepoPage {...props} repo={repo} />;
  }
  return <SettingsHome {...props} section={section} />;
}
