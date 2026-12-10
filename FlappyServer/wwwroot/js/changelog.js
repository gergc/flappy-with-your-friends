import { apiFetch } from './client-build.js';
const $ = id => document.getElementById(id);
const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' });

function appendInline(container, text) {
  const markup = /(\*\*([^*]+)\*\*|\*([^*]+)\*|\x60([^\x60]+)\x60)/g;
  let offset = 0;
  for (const match of text.matchAll(markup)) {
    container.append(text.slice(offset, match.index));
    const part = document.createElement(match[2] ? 'strong' : match[3] ? 'em' : 'code');
    part.textContent = match[2] ?? match[3] ?? match[4];
    container.append(part);
    offset = match.index + match[0].length;
  }
  container.append(text.slice(offset));
}

function renderNotes(container, body) {
  container.replaceChildren();
  let block = null;
  for (const line of body.split(/\r?\n/)) {
    if (!line.trim()) {
      block = null;
      continue;
    }
    const heading = /^(#{1,3})\s+(.+)$/.exec(line);
    const item = /^([-*]|\d+\.)\s+(.+)$/.exec(line);
    if (heading) {
      const node = document.createElement(heading[1].length === 1 ? 'h4' : 'h5');
      appendInline(node, heading[2]);
      container.append(node);
      block = null;
    } else if (item) {
      const kind = item[1].endsWith('.') ? 'ol' : 'ul';
      if (block?.localName !== kind) {
        block = document.createElement(kind);
        container.append(block);
      }
      const node = document.createElement('li');
      appendInline(node, item[2]);
      block.append(node);
    } else {
      if (block?.localName === 'p') block.append(document.createElement('br'));
      else {
        block = document.createElement('p');
        container.append(block);
      }
      appendInline(block, line);
    }
  }
}

function renderEntry(container, title, body, publishedUtc) {
  const heading = document.createElement('h3');
  heading.textContent = title;
  container.replaceChildren(heading);
  if (publishedUtc) {
    const date = document.createElement('time');
    date.dateTime = publishedUtc;
    date.textContent = dateFormat.format(new Date(publishedUtc));
    container.append(date);
  }
  const notes = document.createElement('div');
  notes.className = 'changelog-notes';
  renderNotes(notes, body);
  container.append(notes);
}

async function request(path, options) {
  const response = await apiFetch(path, options);
  if (response.status === 204) return;
  const data = await response.json().catch(() => null);
  if (!response.ok) throw new Error(data?.error || 'The server could not complete the request.');
  return data;
}

function guestReadId() {
  try { return Number(localStorage.getItem('flappy-changelog-read')) || 0; }
  catch { return 0; }
}

export function initChangelog() {
  const dialog = $('changelog-dialog');
  const badge = $('changelog-new');
  const entries = $('changelog-entries');
  const status = $('changelog-status');
  let generation = 0;
  let guestSeen = guestReadId();

  function updateBadge({ latestId, readId }) {
    badge.hidden = latestId <= (readId ?? Math.max(guestSeen, guestReadId()));
  }

  async function refresh() {
    const current = ++generation;
    try {
      const data = await request('/api/changelog');
      if (current === generation) updateBadge(data);
    } catch { /* Leave the last known status visible until the next refresh. */ }
  }

  let opening = 0;
  dialog.addEventListener('close', () => { ++opening; });
  $('btn-changelog').addEventListener('click', async () => {
    const current = ++opening;
    entries.replaceChildren();
    status.textContent = 'Loading changelog…';
    dialog.showModal();
    try {
      const data = await request('/api/changelog?history=true');
      if (!dialog.open || current !== opening) return;
      status.textContent = data.entries.length ? '' : 'No updates have been published yet.';
      for (const entry of data.entries) {
        const article = document.createElement('article');
        article.className = 'changelog-entry';
        renderEntry(article, entry.title, entry.body, entry.publishedUtc);
        entries.append(article);
      }
      if (data.readId === null) {
        guestSeen = Math.max(guestSeen, guestReadId(), data.latestId);
        await request('/api/device/read/' + data.latestId, { method: 'POST' });
      } else if (data.latestId > data.readId) {
        await request('/api/changelog/' + data.latestId + '/read', { method: 'POST' });
      }
      refresh();
    } catch {
      if (dialog.open && current === opening) {
        status.textContent = entries.childElementCount ? 'Could not save your read status.' : 'Could not load the changelog.';
      }
    }
  });

  const title = $('changelog-title');
  const body = $('changelog-body');
  const preview = $('changelog-preview');
  const publish = $('changelog-publish');
  const deleteButton = $('changelog-delete');
  const publishStatus = $('changelog-publish-status');
  const updatePreview = () => {
    renderEntry(preview, title.value.trim() || 'Untitled update', body.value);
    title.classList.toggle('is-edited', title.value !== (selected?.title ?? ''));
    body.classList.toggle('is-edited', body.value !== (selected?.body ?? ''));
    publish.form.classList.toggle('has-edits', dirty());
  };
  title.addEventListener('input', updatePreview);
  body.addEventListener('input', updatePreview);

  const picker = $('changelog-entry-picker');
  let entriesById = new Map();
  let selected = null;
  let editorRequest = 0;
  const dirty = () => title.value !== (selected?.title ?? '') || body.value !== (selected?.body ?? '');

  updatePreview();

  function selectEntry(entry) {
    selected = entry;
    picker.value = entry ? String(entry.id) : '';
    title.value = entry?.title ?? '';
    body.value = entry?.body ?? '';
    publish.textContent = entry ? 'Save changes' : 'Publish changelog';
    deleteButton.hidden = !entry;
    updatePreview();
  }

  async function loadEditor() {
    const generation = ++editorRequest;
    try {
      const data = await request('/api/changelog?history=true', { cache: 'no-store' });
      if (generation !== editorRequest) return;
      entriesById = new Map(data.entries.map(entry => [String(entry.id), entry]));
      picker.replaceChildren(new Option('New entry', ''));
      for (const entry of data.entries) {
        picker.add(new Option(dateFormat.format(new Date(entry.publishedUtc)) + ' · ' + entry.title, String(entry.id)));
      }
      picker.value = selected ? String(selected.id) : '';
      if (selected && !dirty()) selectEntry(entriesById.get(picker.value) ?? null);
    } catch (error) {
      if (generation === editorRequest) publishStatus.textContent = error.message;
    }
  }

  picker.addEventListener('change', () => {
    if (dirty() && !confirm('Discard unsaved changelog changes?')) {
      picker.value = selected ? String(selected.id) : '';
      return;
    }
    selectEntry(entriesById.get(picker.value) ?? null);
    publishStatus.textContent = '';
  });

  $('changelog-tools').addEventListener('click', event => {
    const format = event.target.closest('[data-format]')?.dataset.format;
    if (!format || body.readOnly) return;
    let start = body.selectionStart;
    let end = body.selectionEnd;
    const inline = { bold: '**', italic: '*', code: '\x60' }[format];
    let replacement;
    if (inline) {
      replacement = inline + (body.value.slice(start, end) || 'text') + inline;
    } else {
      start = start === 0 ? 0 : body.value.lastIndexOf('\n', start - 1) + 1;
      if (end > start && body.value[end - 1] === '\n') --end;
      const nextBreak = body.value.indexOf('\n', end);
      end = nextBreak === -1 ? body.value.length : nextBreak;
      replacement = (body.value.slice(start, end) || 'text').split('\n').map((line, i) => {
        const prefix = format === 'heading' ? '## ' : format === 'bullets' ? '- ' : (i + 1) + '. ';
        return prefix + line;
      }).join('\n');
    }
    if (body.value.length - (end - start) + replacement.length > body.maxLength) return;
    body.setRangeText(replacement, start, end, 'select');
    body.focus();
    if (inline) body.setSelectionRange(start + inline.length, start + replacement.length - inline.length);
    updatePreview();
  });

  async function changeEntry(message, action) {
    if (publish.disabled) return;
    ++editorRequest;
    picker.disabled = publish.disabled = deleteButton.disabled = title.readOnly = body.readOnly = true;
    publishStatus.textContent = message;
    try {
      await action();
      await loadEditor();
      refresh();
    } catch (error) {
      publishStatus.textContent = error.message;
    } finally {
      picker.disabled = publish.disabled = deleteButton.disabled = title.readOnly = body.readOnly = false;
    }
  }

  $('changelog-form').addEventListener('submit', event => {
    event.preventDefault();
    changeEntry(selected ? 'Saving…' : 'Publishing…', async () => {
      const editing = selected !== null;
      const saved = await request(editing ? '/api/admin/changelog/' + selected.id : '/api/admin/changelog', {
        method: editing ? 'PUT' : 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ title: title.value, body: body.value, originalTitle: selected?.title, originalBody: selected?.body }),
      });
      selectEntry(editing ? saved : null);
      publishStatus.textContent = editing ? 'Changes saved.' : 'Changelog published.';
    });
  });

  deleteButton.addEventListener('click', () => {
    const entry = selected;
    if (!entry || !confirm('Permanently delete “' + entry.title + '” from the changelog?')) return;
    changeEntry('Deleting…', async () => {
      await request('/api/admin/changelog/' + entry.id, { method: 'DELETE' });
      entriesById.delete(String(entry.id));
      for (const option of picker.options) {
        if (option.value === String(entry.id)) { option.remove(); break; }
      }
      selectEntry(null);
      publishStatus.textContent = 'Entry deleted.';
    });
  });

  refresh();
  setInterval(refresh, 30000);
  window.addEventListener('focus', refresh);
  window.addEventListener('storage', event => {
    if (event.key === 'flappy-changelog-read') refresh();
  });
  return { refresh, loadEditor, setGuestReadId(id) { guestSeen = Math.max(guestSeen, id); refresh(); } };
}
