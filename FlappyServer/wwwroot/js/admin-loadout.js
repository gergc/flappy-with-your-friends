import { WorldRenderer } from './world3d.js';

// Load the same catalogs the player menu uses. Only changed selections are sent
// so a purchase or equip made since the admin opened the editor is preserved.
export function createAdminLoadout(controls, inventory, canvas, specialChoices, repaint) {
  const slots = new Map();
  const ownership = new Map();
  let skins, items, renderer, catalog;
  const labels = { skin: 'Bird', hand: 'Hand-held', head: 'Headwear', face: 'Eyewear', trail: 'Trail', theme: 'Theme' };

  function addSlot(slot, options) {
    const label = document.createElement('label');
    label.className = 'admin-control';
    label.textContent = labels[slot] ?? slot;
    const select = document.createElement('select');
    if (slot !== 'theme' && slot !== 'skin') select.add(new Option('None', ''));
    for (const item of options) select.add(new Option(item.name, item.id));
    label.append(select);
    controls.append(label);
    slots.set(slot, select);
    select.addEventListener('change', () => {
      const owned = ownership.get(select.value);
      if (owned) owned.checked = true;
      const required = slot === 'skin' && skins.find(skin => skin.id === select.value)?.requiresAccessory;
      if (required) specialChoices.querySelector(`input[value="${required}"]`).checked = true;
      repaint();
    });
  }

  function load(request) {
    return catalog ??= Promise.all([request('/api/skins'), request('/api/customization')]).then(([birds, shop]) => {
      skins = birds.skins;
      items = shop.items;
      addSlot('skin', skins);
      for (const slot of new Set(items.map(item => item.slot))) addSlot(slot, items.filter(item => item.slot === slot));
      for (const item of items.filter(item => item.isStoreItem)) {
        const label = document.createElement('label');
        const checkbox = document.createElement('input');
        checkbox.type = 'checkbox';
        label.append(checkbox, item.name);
        inventory.append(label);
        ownership.set(item.id, checkbox);
        checkbox.addEventListener('change', () => {
          const select = slots.get(item.slot);
          if (!checkbox.checked && select.value === item.id) select.value = item.slot === 'theme' ? 'classic' : '';
          repaint();
        });
      }
    }).catch(error => { catalog = null; throw error; });
  }

  function selectUser(user) {
    for (const [slot, select] of slots) {
      const equipped = items.find(item => item.slot === slot && (user.wallet.equipped & item.accessory));
      const value = slot === 'skin' ? user.skin : slot === 'theme' ? user.wallet.theme : equipped?.id ?? '';
      select.value = select.dataset.saved = value;
    }
    for (const [id, input] of ownership) input.defaultChecked = input.checked = user.wallet.owned.includes(id);
  }

  function preview(admin, special) {
    const select = slots.get('skin');
    const skin = skins.find(s => s.id === select.value);
    if (skin?.requiresAccessory && !(special & skin.requiresAccessory)) select.value = 'default';
    let flags = special;
    for (const item of items) if (slots.get(item.slot).value === item.id) flags |= item.accessory;
    renderer ??= new WorldRenderer(canvas);
    renderer.drawPreview(select.value, admin, flags, slots.get('theme').value, 0);
    return select.value;
  }

  function changes() {
    const edit = { slots: {}, ownership: {} };
    for (const [slot, select] of slots) {
      if (select.value === select.dataset.saved) continue;
      if (slot === 'skin') edit.skin = select.value;
      else edit.slots[slot] = select.value || null;
    }
    for (const [id, input] of ownership) {
      if (input.checked !== input.defaultChecked) edit.ownership[id] = input.checked;
    }
    return edit.skin || Object.keys(edit.slots).length || Object.keys(edit.ownership).length ? edit : undefined;
  }
  return { load, selectUser, preview, changes };
}
