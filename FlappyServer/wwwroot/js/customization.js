import { drawBirdSprite } from './birds.js';
import { WorldRenderer } from './world3d.js';

export function createCustomization({ getAccount, isOpen, loadSkins }) {
  const $ = id => document.getElementById(id);
  const list = $('customization-items');
  const status = $('customization-status');
  const tabs = [...$('customization-tabs').querySelectorAll('button')];
  const canvas = $('customization-preview');
  const reset = $('btn-preview-reset');
  let renderer, catalog, preview, busy = false;
  let category = 'skins';

  function loadItems() {
    return catalog ??= fetch('/api/customization')
      .then(async res => {
        if (!res.ok) throw new Error();
        return (await res.json()).items;
      })
      .catch(error => { catalog = undefined; throw error; });
  }

  function drawPreview(now) {
    const account = getAccount();
    const wallet = account?.wallet;
    let skin = account?.skin ?? 'default';
    let accessories = account?.accessories ?? 0;
    let equipped = wallet?.equipped ?? 0;
    let theme = wallet?.theme ?? 'classic';
    if (preview?.category === 'skins') skin = preview.item.id;
    else if (preview?.item.slot === 'theme') theme = preview.item.id;
    else if (preview) equipped = (equipped & ~preview.slotMask) | preview.item.accessory;
    renderer ??= new WorldRenderer(canvas);
    renderer.drawPreview(skin, account?.admin ?? false, accessories | equipped, theme, now);
  }

  function updatePreviewLabel() {
    $('customization-preview-name').textContent = preview ? `Previewing ${preview.item.name}` : 'Current look';
    reset.hidden = !preview;
  }

  async function render() {
    if (!isOpen()) return;
    const account = getAccount();
    const balance = $('coin-balance');
    balance.hidden = !account?.wallet;
    balance.textContent = account?.wallet ? `${account.wallet.coins.toLocaleString()} coins` : '';
    $('btn-customization-login').hidden = !!account;
    $('coin-hint').textContent = account
      ? 'Earn coins starting with pipe 11 in solo and multiplayer. Get a bonus every 25 coin-earning pipes.'
      : 'Log in to earn coins and equip cosmetics.';
    $('customization-hint').textContent = {
      skins: account ? `Level ${account.level} · Earn XP to unlock birds.` : 'Earn XP to unlock birds.',
      accessories: 'Equip one hat, one face accessory, and one trail.',
      themes: 'Change the scenery, pipes, and title screen on your device.',
    }[category];
    updatePreviewLabel();

    const section = category;
    let items;
    try {
      items = await (section === 'skins' ? loadSkins() : loadItems());
    } catch {
      if (isOpen() && category === section) status.textContent = 'Could not load the catalog. Reopen this section to retry.';
      return;
    }
    if (!isOpen() || category !== section || account !== getAccount()) return;
    list.replaceChildren();
    const allowed = items.filter(item => section === 'skins'
      ? !item.requiresAccessory || (account?.accessories & item.requiresAccessory)
      : (item.slot === 'theme') === (section === 'themes'));
    for (const item of allowed) {
      const slotMask = section === 'accessories'
        ? allowed.filter(option => option.slot === item.slot).reduce((mask, option) => mask | option.accessory, 0) : 0;
      list.append(makeCard(item, section, account, slotMask));
    }
  }

  function makeCard(item, section, account, slotMask) {
    const isSkin = section === 'skins';
    const wallet = account?.wallet;
    const owned = isSkin ? (account?.level ?? -1) >= item.unlockLevel
      : item.price === 0 || wallet?.owned.includes(item.id);
    const equipped = isSkin ? account?.skin === item.id
      : item.slot === 'theme' ? (wallet?.theme ?? 'classic') === item.id : !!(wallet?.equipped & item.accessory);
    const card = document.createElement('article');
    card.id = 'cosmetic-' + item.id;
    card.className = 'skin-card' + (equipped ? ' equipped' : '') + (owned ? '' : ' locked');
    if (isSkin) {
      const thumb = document.createElement('canvas');
      thumb.width = thumb.height = 144;
      thumb.setAttribute('aria-hidden', 'true');
      const ctx = thumb.getContext('2d');
      ctx.setTransform(3, 0, 0, 3, 66, 75);
      ctx.rotate(-0.12);
      drawBirdSprite(ctx, item.id, account?.admin, (account?.accessories ?? 0) | (wallet?.equipped ?? 0));
      card.append(thumb);
    }
    const name = document.createElement('h3');
    name.className = 'skin-name';
    name.textContent = item.name;
    const state = document.createElement('p');
    state.className = 'skin-state';
    state.textContent = equipped ? 'Equipped'
      : isSkin ? item.requiresAccessory ? 'Special'
        : owned ? 'Unlocked' : item.unlockLevel ? `Level ${item.unlockLevel}` : 'Starter skin'
      : owned ? 'Owned' : `${item.price} coins`;

    const actions = document.createElement('div');
    actions.className = 'cosmetic-actions';
    const previewButton = document.createElement('button');
    previewButton.type = 'button';
    previewButton.className = 'glossy alt menu-button';
    previewButton.textContent = 'Preview';
    previewButton.setAttribute('aria-label', `Preview ${item.name}`);
    previewButton.addEventListener('click', () => {
      preview = { item, category: section, slotMask };
      updatePreviewLabel();
    });
    actions.append(previewButton);

    if (isSkin ? !equipped : wallet && (item.slot !== 'theme' || !equipped)) {
      const action = isSkin ? 'equip' : !owned ? 'buy' : equipped ? 'remove' : 'equip';
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'glossy menu-button' + (isSkin && !owned ? ' locked-equip' : '');
      button.textContent = { buy: 'Buy', equip: 'Equip', remove: 'Remove' }[action];
      button.setAttribute('aria-label', `${button.textContent} ${item.name}`);
      button.disabled = busy || (isSkin && !owned) || (action === 'buy' && wallet.coins < item.price);
      button.addEventListener('click', () => change(item, section, action, card));
      actions.append(button);
    }
    card.append(name, state, actions);
    return card;
  }

  async function change(item, section, action, card) {
    if (busy) return;
    const name = getAccount()?.name;
    const isSkin = section === 'skins';
    busy = true;
    for (const button of list.querySelectorAll('.cosmetic-actions button:not(.alt)')) button.disabled = true;
    status.textContent = '';
    try {
      const response = await fetch(isSkin ? '/api/auth/skin' : '/api/auth/customization', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(isSkin ? { skin: item.id } : { item: item.id, action }),
      });
      const data = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(data.error || 'Could not save that change.');
      const account = getAccount();
      if (account?.name !== name) return;
      if (isSkin) account.skin = data.skin;
      else account.wallet = data;
      if (action !== 'buy') preview = null;
      status.textContent = `${item.name} ${{ buy: 'purchased', equip: 'equipped', remove: 'removed' }[action]}.`;
    } catch (error) {
      status.textContent = error.message;
    } finally {
      busy = false;
      const restoreFocus = card.contains(document.activeElement) || document.activeElement === document.body;
      await render();
      if (isOpen() && category === section && restoreFocus)
        ($(card.id)?.querySelector('.cosmetic-actions button:not(.alt):enabled')
          ?? $(card.id)?.querySelector('.cosmetic-actions .alt'))?.focus();
    }
  }

  for (const tab of tabs) {
    tab.addEventListener('click', () => {
      category = tab.dataset.category;
      for (const button of tabs) {
        button.setAttribute('aria-pressed', String(button === tab));
        button.classList.toggle('alt', button !== tab);
      }
      preview = null;
      status.textContent = '';
      list.replaceChildren();
      render();
    });
  }
  reset.addEventListener('click', () => {
    preview = null;
    updatePreviewLabel();
    tabs.find(tab => tab.dataset.category === category)?.focus({ preventScroll: true });
  });

  return {
    open() { tabs[0].click(); },
    render,
    drawPreview,
  };
}
