import { clientBuild, checkBuild, requireUpdate } from './client-build.js';

const status = document.getElementById('startup-status');
if (!clientBuild || clientBuild !== new URL(import.meta.url).searchParams.get('build')) {
  requireUpdate();
} else {
  while (!(await checkBuild())) {
    status.textContent = 'Connecting to the game server…';
    status.hidden = false;
    await new Promise(resolve => setTimeout(resolve, 3000));
  }
  status.textContent = 'Loading your preferences…';
  window.addEventListener('pageshow', checkBuild);
  window.addEventListener('focus', checkBuild);
  document.addEventListener('visibilitychange', () => { if (!document.hidden) checkBuild(); });
  setInterval(() => { if (!document.hidden) checkBuild(); }, 30000);
  try {
    await import('./main.js');
  } catch (error) {
    await checkBuild();
    status.textContent = 'The game could not load. Refresh the page to try again.';
    status.hidden = false;
    throw error;
  }
}
