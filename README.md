# Ready Or Not Better Presence

**[⬇️ Télécharger l'installateur](https://github.com/TheUnknownMurda/Ready-Or-Not-Better-Presence/releases/latest/download/Ready-Or-Not-Better-Presence-Setup.exe)** · Windows 10/11 · Ready or Not (Steam)

Montre sur ton profil Discord où tu en es dans **Ready or Not**, en direct et en anglais : la mission, les suspects, les objectifs, ta santé, ton escouade et la note finale.

Le jeu est **seulement lu** : aucun mod, rien d'injecté, aucun fichier du jeu modifié.

```
A Lethal Obsession · Barricaded Suspects
2 arrested · 1 neutralized
10:21 elapsed
```

## Ce qui s'affiche

| Situation | Ligne 1 | Ligne 2 |
|---|---|---|
| Menu principal | In the main menu | |
| Poste de police | At the police station | Preparing the next mission / Public lobby / Friends lobby |
| Mode Commandant | Commander Mode (Ironman) | At the police station · 7 missions completed |
| Briefing | Thank You, Come Again · Barricaded Suspects | Briefing and loadout |
| En mission | Thank You, Come Again · Barricaded Suspects | alterne entre les trois lignes ci-dessous |
| Pause | Thank You, Come Again · Barricaded Suspects | Paused |
| Fin de mission | Thank You, Come Again · Mission complete | Grade A · 2875/3070 pts |

En mission, la ligne 2 change toutes les 12 secondes, et revient à la première dès qu'il se passe quelque chose :

- `2 arrested · 4 neutralized · 3 civilians rescued`
- `Objectives 1/5 · Find Crystal Leighton`
- `Health 75% · Squad 5/5 · Supernova`

S'ajoutent le chrono de la mission, le lieu et la difficulté au survol du logo, et le nombre de joueurs en multijoueur.
Tout reste en anglais même si le jeu est dans une autre langue, y compris les noms des missions, des objectifs et des armes.

Un bouton « Get This Presence » mène à la page de téléchargement. Les autres le voient, pas toi.

## Installation

1. **[Télécharge l'installateur](https://github.com/TheUnknownMurda/Ready-Or-Not-Better-Presence/releases/latest/download/Ready-Or-Not-Better-Presence-Setup.exe)** (environ 35 Mo).
2. **Lance-le.** Il n'est pas signé : si Windows affiche « Windows a protégé votre ordinateur », clique sur « Informations complémentaires », puis « Exécuter quand même ».
3. **Lance le jeu** avec Discord ouvert (l'application de bureau, pas le navigateur).

Rien d'autre à installer : .NET est inclus, et les droits d'administrateur ne sont pas nécessaires. Une case de l'installateur ajoute une icône sur le Bureau.

- **Mettre à jour :** lance l'installateur de la nouvelle version, tes réglages sont gardés.
- **Désinstaller :** Paramètres Windows > Applications > Ready Or Not Better Presence.

## Réglages

Clic droit sur l'icône près de l'horloge > « Modifier la configuration », puis quitte et relance l'app.

| Clé | Rôle |
|---|---|
| `clientId` | Identifiant de l'application Discord |
| `largeImage` | Nom de l'image dans les Rich Presence Assets |
| `rotationSeconds` | Durée de chaque ligne en mission (5 minimum) ; `0` pour ne montrer que les suspects |

## Ça ne marche pas ?

« Voir le journal », dans le menu de l'icône, montre tout ce que l'app lit et envoie.

| Symptôme | Solution |
|---|---|
| Rien sur Discord | Discord doit être ouvert, avec le partage d'activité autorisé dans ses paramètres (Confidentialité des activités). |
| Deux activités Ready or Not | Discord détecte aussi le jeu tout seul. Désactive sa détection dans Paramètres > Jeux enregistrés. |
| L'app met du temps à démarrer la première fois | Un antivirus comme Avast peut analyser un programme inconnu pendant une minute. |
| « In game », sans détails | Le jeu est lancé en administrateur, ou une mise à jour a changé son moteur. Le journal en donne la raison. |

## Fonctionnement et limites

- L'app lit l'état de la partie dans la mémoire du jeu, en lecture seule, et le transmet au Discord ouvert sur le même PC. Elle ne se connecte pas à Internet.
- Les données sont retrouvées par leur nom dans le moteur Unreal, donc les mises à jour ordinaires du jeu ne posent pas de problème.
- Le nombre de suspects restants n'est volontairement pas affiché : le jeu le cache au joueur.
- Quand un autre joueur héberge la partie, la difficulté n'apparaît pas, car le jeu ne la transmet pas, et le compteur peut oublier des suspects que le jeu a retirés.
- Discord accepte 5 changements par tranche de 20 secondes ; au-delà, seul l'état le plus récent est envoyé.

## Compiler

Il faut le [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) et [Inno Setup 6](https://jrsoftware.org/isdl.php). L'installateur est créé dans `dist` :

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

---

Projet de fan, non affilié à VOID Interactive ni à Discord. Licence [MIT](LICENSE) ; .NET, inclus dans l'installateur, est aussi sous licence MIT.
