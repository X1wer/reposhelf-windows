<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# Adatkezelési tájékoztató

[English version](PRIVACY_POLICY.md)

A RepoShelf Windowsnak nincs szervere, nem kér fiókot, nem végez statisztikai adatgyűjtést és nem jelenít meg
hirdetést. Rólad semmit nem gyűjt.

## Mi kerül ki a számítógépről

A RepoShelf kizárólag a GitHubbal kommunikál (a [SECURITY.md](SECURITY.md)-ben felsorolt címekkel), HTTPS-en, hogy:

- letöltse a katalógust és az ikonjait a katalógus repójából;
- lekérdezze a repók és kiadásaik nyilvános adatait (GitHub REST API, bejelentkezés nélkül);
- letöltse a kiadási fájlokat, az ellenőrzőösszeg-fájlokat, a leírások képeit (csak kérésre) és a tulajdonosok
  profilképét;
- megnézze, van-e új RepoShelf-verzió (ha ezt bekapcsoltad).

Mint minden weboldal, a GitHub is látja az IP-címedet, az időpontot, a kért címeket, valamint a RepoShelf nevét és
verzióját (`User-Agent: RepoShelf-Windows/<verzió>`). Ezekre a GitHub saját adatvédelmi nyilatkozata vonatkozik. A
RepoShelf semmilyen azonosítót, applistát vagy más rólad szóló adatot nem küld.

A leírásokban lévő, GitHubon kívülre mutató hivatkozások csak megerősítés után nyílnak meg a böngésződben.

## Mi marad a gépeden

A `%LOCALAPPDATA%\RepoShelf Windows` mappában: az applistád (telepített, követett, kedvenc programok, a rögzített
aláírók és fájllisták), a beállítások, a frissítési előzmények, a GitHub-válaszok és ikonok gyorsítótára, a félbemaradt
letöltések és a hibanapló. A programok a `%LOCALAPPDATA%\Programs\RepoShelf Apps` mappába kerülnek. A RepoShelf
létrehozza a Start menü és az asztal parancsikonjait, a *Gépház → Alkalmazások* bejegyzéseit, a háttérellenőrzés
ütemezett feladatát és az értesítésekhez használt `reposhelf-windows:` hivatkozást – mindezt csak az aktuális
felhasználónak.

Az applista exportálása csak oda ír fájlt, ahová te választod; titkot és aláíró-adatot nem tartalmaz.

## Az adatok törlése

Ha a RepoShelfet a *Gépház → Alkalmazások* részben eltávolítod, törlődik a programfájlja, a parancsikonjai, az ütemezett
feladata és a beállításjegyzék-bejegyzései, és – ha bejelölöd – az adatmappája is (a Lomtárba). Az általa telepített
programok a gépen maradnak, amíg el nem távolítod őket.
