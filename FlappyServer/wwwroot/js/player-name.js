export const ADMIN_NAME_GOLD = '#ffd76b';

export function setPlayerName(element, name, admin) {
  element.textContent = name;
  element.classList.toggle('admin-name', !!admin);
  return element;
}

export function playerName(name, admin) {
  return setPlayerName(document.createElement('span'), name, admin);
}
