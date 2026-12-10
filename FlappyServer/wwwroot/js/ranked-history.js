import { apiFetch } from './client-build.js';
import { playerName } from './player-name.js';

export function createRankedHistory(panel, endpoint) {
  const heading = document.createElement('h2');
  heading.textContent = 'Ranked 1v1 history';
  const status = document.createElement('p');
  status.setAttribute('role', 'status');
  const matches = document.createElement('ul');
  const controls = document.createElement('div');
  controls.className = 'admin-pagination';
  const previous = document.createElement('button');
  const next = document.createElement('button');
  const pageLabel = document.createElement('span');
  for (const [button, label] of [[previous, 'Previous'], [next, 'Next']]) {
    button.type = 'button';
    button.className = panel.id === 'profile-ranked-history' ? 'glossy alt menu-button' : 'admin-button';
    button.textContent = label;
  }
  controls.append(previous, pageLabel, next);
  panel.append(heading, controls, status, matches);

  const date = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });
  const elo = new Intl.NumberFormat(undefined, { maximumFractionDigits: 0 });
  let request = 0;
  let player;
  let page;

  async function load(targetPage) {
    const id = ++request;
    panel.hidden = false;
    controls.hidden = true;
    matches.replaceChildren();
    status.textContent = 'Loading match history…';
    try {
      const query = new URLSearchParams({ name: player, page: targetPage });
      const response = await apiFetch(endpoint + '?' + query);
      if (id !== request) return;
      if (response.status === 403 && endpoint.startsWith('/api/profile/')) {
        status.textContent = 'This player has hidden their match history.';
        return;
      }
      if (response.status === 404 && endpoint.startsWith('/api/profile/')) {
        status.textContent = 'No Ranked 1v1 matches recorded yet.';
        return;
      }
      if (!response.ok) throw new Error();
      const data = await response.json();
      if (id !== request) return;
      page = data.page;
      status.textContent = data.matches.length ? '' : page === 1
        ? 'No Ranked 1v1 matches recorded yet.' : 'No matches on this page.';
      for (const match of data.matches) {
        const row = document.createElement('li');
        const result = document.createElement('strong');
        result.append((match.forfeit ? match.result + ' by forfeit' : match.result) + ' vs. ',
          playerName(match.opponent, match.opponentAdmin));
        const detail = document.createElement('span');
        detail.textContent = date.format(new Date(match.whenUtc)) + ' · '
          + elo.format(match.eloBefore) + ' → ' + elo.format(match.eloAfter) + ' Elo';
        row.append(result, detail);
        matches.append(row);
      }
      pageLabel.textContent = 'Page ' + page;
      controls.hidden = page <= 1 && !data.hasNext;
      previous.disabled = page <= 1;
      next.disabled = !data.hasNext;
    } catch {
      if (id === request) status.textContent = 'Could not load match history.';
    }
  }

  previous.addEventListener('click', () => load(page - 1));
  next.addEventListener('click', () => load(page + 1));
  return {
    open(name) { player = name; load(1); },
    reset() { request++; panel.hidden = true; matches.replaceChildren(); },
  };
}
