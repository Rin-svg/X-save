# Extension navigateur X-Save

Cette extension Chromium transmet à X-Save l’URL HTTP(S) de l’onglet actif. Elle ne lit pas le contenu des pages et ne possède aucune permission réseau ou d’injection de scripts. L’envoi nécessite un clic explicite.

## Installation

1. Installe X-Save avec l’installateur Windows pour enregistrer le protocole local `xsave://`.
2. Ouvre `edge://extensions` dans Microsoft Edge ou `chrome://extensions` dans Google Chrome.
3. Active le **Mode développeur**, choisis **Charger l’extension non empaquetée** et sélectionne ce dossier `browser-extension`.
4. Épingle l’extension, ouvre une page vidéo ou une playlist HTTP(S), puis clique son icône et confirme **Envoyer à X-Save**.

X-Save demande confirmation avant d’ouvrir le lien dans le module approprié. Le téléchargement des médias reste soumis à la sélection et à la confirmation dans X-Save.

## Confidentialité et sécurité

- L’extension n’envoie pas l’URL à un serveur tiers.
- Les pages `chrome://`, `edge://`, `file://` et les autres protocoles sont refusés.
- L’application valide à nouveau le protocole et l’URL reçus ; seuls les liens HTTP(S) sans identifiants intégrés sont acceptés.
- La désinstallation de X-Save supprime l’association du protocole `xsave://`.
