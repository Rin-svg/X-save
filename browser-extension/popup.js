"use strict";

const status = document.getElementById("status");
const pageTitle = document.getElementById("page-title");
const pageUrl = document.getElementById("page-url");
const sendButton = document.getElementById("send");

let activeUrl = null;

chrome.tabs.query({ active: true, lastFocusedWindow: true }, (tabs) => {
  const tab = tabs[0];
  if (!tab || typeof tab.url !== "string") {
    status.textContent = "Impossible de lire l’onglet actif.";
    return;
  }

  let url;
  try {
    url = new URL(tab.url);
  } catch {
    status.textContent = "L’adresse de cet onglet n’est pas valide.";
    return;
  }

  if (url.protocol !== "https:" && url.protocol !== "http:") {
    status.textContent = "X-Save accepte uniquement les pages Web HTTP ou HTTPS.";
    return;
  }

  activeUrl = url.href;
  pageTitle.textContent = tab.title || url.hostname;
  pageUrl.textContent = activeUrl;
  status.textContent = "Vérifie la page, puis confirme l’envoi.";
  sendButton.disabled = false;
});

sendButton.addEventListener("click", () => {
  if (!activeUrl) {
    return;
  }

  const handoff = `xsave://download?url=${encodeURIComponent(activeUrl)}`;
  status.textContent = "Ouverture de X-Save…";
  sendButton.disabled = true;
  window.location.href = handoff;
});
