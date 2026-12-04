# Benchmark HTTP local

Le benchmark génère un fichier déterministe en mémoire et le sert depuis Kestrel sur `127.0.0.1`. Chaque connexion est limitée indépendamment; le client télécharge le même fichier avec plusieurs nombres de connexions et vérifie le SHA-256 avant de publier le débit. Les résultats mesurent le moteur et la machine locale, pas une liaison Internet ni une comparaison avec IDM.

## Mesure de référence

Mesure de validation du 4 décembre 2026 :

| Taille | Plafond par connexion | Runs | Connexions | Temps (s) | Débit (MiB/s) | SHA-256 |
|---:|---:|---:|---:|---:|---:|---|
| 1 024 MiB | 64 MiB/s | 1 | 1 | 34,86 | 29,37 | `9CC5601236C455C6AF19A76E64D2D95953A93B10EEB8B8B756A57090E1499B3E` |
| 1 024 MiB | 64 MiB/s | 1 | 4 | 17,10 | 59,87 | `9CC5601236C455C6AF19A76E64D2D95953A93B10EEB8B8B756A57090E1499B3E` |
| 1 024 MiB | 64 MiB/s | 1 | 8 | 18,05 | 56,73 | `9CC5601236C455C6AF19A76E64D2D95953A93B10EEB8B8B756A57090E1499B3E` |
| 1 024 MiB | 64 MiB/s | 1 | 16 | 21,07 | 48,61 | `9CC5601236C455C6AF19A76E64D2D95953A93B10EEB8B8B756A57090E1499B3E` |

Il s'agit d'un seul run par valeur, utile pour valider l'intégrité et le fonctionnement du benchmark, pas d'une comparaison statistique. La machine de mesure était sous Windows 11 avec .NET SDK 10.0.404. Le débit plafonne et baisse à forte concurrence sur cette machine; augmenter le nombre de connexions n'améliore donc pas toujours le résultat.

## Reproduire

```powershell
dotnet run --project tools/HyperFetch.Bench -c Release -- --size-mib 1024 --limit-mib-per-connection 64 --connections 1,4,8,16 --rounds 3
```

Le programme affiche la médiane des durées et le SHA-256 par configuration. Pour comparer à IDM, effectuer des runs alternés sur le même fichier, le même disque et la même machine; consigner la configuration IDM et publier la médiane de plusieurs runs. Aucune comparaison IDM n'a encore été mesurée.
