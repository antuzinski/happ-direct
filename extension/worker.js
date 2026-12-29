const host = 'local.happ_direct';
const busy = new Set();

async function indicate(tabId, text, color, title) {
  await Promise.all([
    chrome.action.setBadgeBackgroundColor({tabId, color}),
    chrome.action.setBadgeText({tabId, text}),
    chrome.action.setTitle({tabId, title})
  ]);
}

async function addSite(tab) {
  const tabId = tab.id;
  if (busy.has(tabId)) return;
  busy.add(tabId);
  try {
    const url = URL.parse(tab.url);
    if (!url || !['https:', 'http:'].includes(url.protocol)) {
      return await indicate(tabId, '!', '#B83026', 'Откройте сайт по HTTP или HTTPS');
    }
    const hostname = url.hostname.replace(/\.$/, '');
    await indicate(tabId, '…', '#3453BD', 'Проверяю Direct для ' + hostname);
    const result = await chrome.runtime.sendNativeMessage(host, {hostname});
    if (result.error) {
      await indicate(tabId, '!', '#B83026', result.error);
    } else if (result.warning) {
      await indicate(tabId, '!', '#A75200', result.warning);
    } else {
      const known = result.status === 'exists';
      const title = hostname + (known ? ' уже в Direct' : ' добавлен в Direct') +
        ' · ' + result.profile + (result.restarted ? ' · Happ перезапущен' : '');
      await indicate(tabId, known ? '=' : '✓', '#047658', title);
    }
  } catch (error) {
    console.error(error.message);
    await indicate(tabId, '!', '#B83026', 'Нет ответа от помощника Happ Direct. Проверьте VPN и запустите Install.cmd.');
  } finally {
    busy.delete(tabId);
  }
}

chrome.action.onClicked.addListener(addSite);
