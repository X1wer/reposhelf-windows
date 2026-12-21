<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# RepoShelf Windows – felhasználói kézikönyv

[English version](USER_GUIDE.md)

A RepoShelf Windows segítségével ingyenes, nyílt forrású programokat telepíthetsz a GitHubról egyetlen gombnyomással,
és naprakészen tarthatod őket. Ugyanaz a cél, mint az androidos RepoShelfnél, csak Windowsra.

## Tartalom

1. [Telepítés](#1-telepítés)
2. [Az ablak részei](#2-az-ablak-részei)
3. [Program telepítése](#3-program-telepítése)
4. [Frissítés](#4-frissítés)
5. [Betűméret, vastagság, színek](#5-betűméret-vastagság-színek)
6. [Saját repó hozzáadása](#6-saját-repó-hozzáadása)
7. [Eltávolítás](#7-eltávolítás)
8. [Automatikus frissítés és értesítések](#8-automatikus-frissítés-és-értesítések)
9. [Mit jelentenek a figyelmeztetések?](#9-mit-jelentenek-a-figyelmeztetések)
10. [Gyakori kérdések](#10-gyakori-kérdések)

## 1. Telepítés

1. Töltsd le a `RepoShelf-Windows-<verzió>-x64.exe` fájlt a
   [Kiadások](https://github.com/X1wer/reposhelf-windows/releases/latest) oldalról.
2. Indítsd el. Ha a Windows azt írja, hogy „A Windows megvédte a számítógépét”, kattints a **További információ**
   feliratra, majd a **Futtatás mindenképp** gombra. Ez azért jelenik meg, mert a RepoShelf Windows még nem rendelkezik
   fizetős kódaláíró tanúsítvánnyal; csak az első indításkor fordul elő.
3. Az üdvözlő oldalon nyomd meg a **RepoShelf telepítése erre a gépre** gombot. Rendszergazdai jog nem kell. Ezután a
   RepoShelf a Start menüben és az asztalon is megtalálható, és a Windows *Gépház → Alkalmazások* listájában is ott van.

Ha nem szeretnéd telepíteni, válaszd a **Használat telepítés nélkül** lehetőséget. Ilyenkor az automatikus
frissítéskeresés és az értesítések nem működnek.

## 2. Az ablak részei

Bal oldalt négy nagy gomb van:

| Gomb | Mit találsz ott |
|---|---|
| **Alkalmazások** | A RepoShelf katalógusának programjai ikonnal és egy mondatos leírással. Fent kereső és kategóriaválasztó. |
| **Saját appjaim** | Amit telepítettél, követsz vagy a kedvenceid közé tettél. |
| **Frissítések** | Az elérhető frissítések, és egy gomb, amely mindet egyszerre frissíti. Ha van frissítés, piros szám jelzi. |
| **Beállítások** | Betűméret, vastagság, színek, nyelv, frissítési beállítások, előzmények. |

## 3. Program telepítése

1. Az **Alkalmazások** oldalon kattints a program csempéjére.
2. A program oldalán legfelül egy nagy kék gomb van: **Letöltés és telepítés**. Nyomd meg.
3. A gomb alatt látszik, mi történik: *A forrás ellenőrzése → Letöltés (százalékkal) → A fájl ellenőrzése →
   Kicsomagolás → Telepítés*. Amikor kész, zöld felirat jelzi: **Kész, telepítve!**, a gomb pedig **Megnyitás** lesz.
4. A program a Start menübe és (ha a beállításokban nem kapcsolod ki) az asztalra is kerül egy ikonnal.

A gomb alatti szürke sor előre megmondja, amit tudni érdemes: a verziót, a méretet, és ha a Windows engedélyt fog
kérni. A legtöbb program úgy települ, hogy **semmilyen Windows-ablak nem jelenik meg**: a RepoShelf a saját
mappádba másolja (`%LOCALAPPDATA%\Programs\RepoShelf Apps\`). Ha egy program csak rendszergazdai telepítővel érhető el,
a Windows megkérdezi, engedélyezed-e: ilyenkor kattints az **Igen** gombra.

A rövid leírás alatt a **Részletek megjelenítése** gomb mutatja a többit: verzió, méret, licenc, digitális aláírás,
az újdonságok és a program teljes leírása (a fejlesztőtől, általában angolul).

## 4. Frissítés

Ha egy programnak új verziója jelenik meg, a program oldalán a nagy gomb **Frissítés** lesz. Egy gombnyomás: a
RepoShelf letölti, ellenőrzi és telepíti, nem kell kétszer nyomni.

- Ha a program éppen nyitva van, a RepoShelf megkérdezi, bezárhatja-e. A **Bezárás és folytatás** gomb úgy zárja be,
  mintha az X-re kattintanál; ha a program mentést kér, előbb mentsd el, amin dolgozol.
- A program **beállításai megmaradnak**. Ha egy beállításfájlt az új verzió is megváltoztat, a régi példányt a
  RepoShelf biztonsági mentésként megtartja (az *Előzmények* között látszik, hová).
- A **Frissítések** oldalon az **Összes frissítése** gomb egymás után mindent frissít.
- A **Keresés most** gomb azonnal megnézi, van-e frissítés.

## 5. Betűméret, vastagság, színek

**Beállítások → Megjelenés**:

- **Betűméret:** az **A−** / **A+** gomb vagy a csúszka 70%-tól 250%-ig állítja, 10%-os lépésekben. A gombok a
  betűkkel együtt nőnek vagy kisebbednek, így minden arányos marad. Az „Így fog kinézni a szöveg” minta azonnal mutatja
  az eredményt. Az üdvözlő oldalon is van A− / A+ gomb.
- **Ikonméret:** *Kicsi*, *Közepes*, *Nagy* vagy *Nagyon nagy*. Ekkorák lesznek az appok ikonjai (kezdőoldal, listák,
  adatlap) és a bal oldali menü ikonjai; a minta mellette mutatja. A betűmérettől függetlenül állítható.
- **Betűvastagság:** *Normál*, *Vastagabb* vagy *Legvastagabb*. Gyengénlátóknak a vastagabb betű sokszor jobban
  olvasható.
- **Színek:** *A Windows szerint*, *Világos* vagy *Sötét*.
- **Nyelv:** *A Windows szerint*, *Magyar* vagy *English*.

Minden gomb nagy, és billentyűzettel is használható: a **Tab** lépteti, az **Enter** vagy a **szóköz** megnyomja,
a kiválasztott elemet vastag keret jelzi.

## 6. Saját repó hozzáadása

Bármilyen nyilvános GitHub-repót felvehetsz, amely Windows-programot ad ki:

1. **Alkalmazások** (vagy **Saját appjaim**) → **GitHub-repó hozzáadása**.
2. Írd be a címét (például `https://github.com/tulajdonos/program`) vagy a `tulajdonos/program` párost, majd
   **Ellenőrzés**.
3. A RepoShelf megnézi, létezik-e, vannak-e kiadásai, és van-e köztük Windowsra telepíthető fájl.
4. **Adatlap megnyitása** → onnan ugyanúgy telepíthető, mint a katalógus programjai.

A magad által hozzáadott programokat senki nem ellenőrizte: csak olyat telepíts, amelyben megbízol.

## 7. Eltávolítás

A program oldalán: **Részletek megjelenítése → Eltávolítás a gépről**. Ha bejelölöd, a program beállításai és adatai
is törlődnek – ezek a **Lomtárba** kerülnek, onnan visszaállíthatók.

A RepoShelffel telepített programok a Windows *Gépház → Alkalmazások* listájában is megjelennek, onnan is
eltávolíthatók.

Magát a RepoShelf Windowst is a *Gépház → Alkalmazások* listájából távolíthatod el. A vele telepített programok
ilyenkor a gépen maradnak, és továbbra is eltávolíthatók a Gépházból.

## 8. Automatikus frissítés és értesítések

**Beállítások → Frissítések**:

- **Frissítések keresése:** *Csak ha kérem*, *6 óránként*, *12 óránként*, *Naponta* (alapértelmezés) vagy *Hetente*.
  A keresést a Windows Feladatütemezője indítja, akkor is, ha a RepoShelf nincs nyitva (csak bejelentkezett
  felhasználónál, és csak a gépre telepített RepoShelf esetén).
- **Értesítés, ha frissítés érhető el:** Windows-értesítés jelenik meg; rákattintva a RepoShelf a Frissítések oldalon
  nyílik meg.
- **Frissítések automatikus telepítése:** alapból ki van kapcsolva. Bekapcsolva a RepoShelf a háttérben csak akkor
  frissít, ha ehhez **semmilyen ablak nem kell**: a program nincs nyitva, a saját mappádba települ (vagy MSIX-csomag),
  és nincs rajta súlyos figyelmeztetés. Minden mást csak jelez.
- **A RepoShelf Windows frissítse magát a GitHubról:** a RepoShelf csak olyan új verziót telepít magából, amelyet a
  saját kiadási kulcsa aláírt.

## 9. Mit jelentenek a figyelmeztetések?

Minden letöltött fájlt a RepoShelf telepítés előtt ellenőriz. Ha valami nem stimmel, **semmit nem telepít**, és piros
keretben elmondja, miért.

| Üzenet | Jelentése |
|---|---|
| *A letöltött fájl sérült vagy megváltozott* | A fájl nem egyezik azzal, amit a GitHub vagy a fejlesztő ellenőrzőösszege megad. |
| *Az app GitHub-oldala már valaki másé* | Az eredeti repót törölték, és valaki más hozott létre egyet ugyanazon a néven. |
| *Más írta alá, mint a korábbiakat* | A digitális aláírás kiadója megváltozott. Ez lehet ártatlan, de támadás jele is. |
| *A digitális aláírás sérült* | A fájlt az aláírás után módosították. |
| *Nem a várt kiadó írta alá* | A katalógus megmondja, ki írja alá a programot (pl. a Notepad++-t a „NOTEPAD++”), és ez nem egyezik. |
| *Nincs digitálisan aláírva* (szürke) | Csak tájékoztatás: kis, nyílt forrású programoknál gyakori. |
| *Nem tett közzé ellenőrzőösszeget* (szürke) | Csak tájékoztatás: a letöltést ekkor csak a biztonságos (HTTPS) kapcsolat védte. |

A katalógusban szereplés **nem biztonsági tanúsítvány**: a programokat független fejlesztők készítik.

## 10. Gyakori kérdések

**Kell internet?** A böngészéshez nem, a telepítéshez és a frissítéshez igen.

**„A GitHub most nem fogad több kérést”** – a GitHub bejelentkezés nélkül óránként 60 kérést enged egy géptől. Várj egy
órát. A RepoShelf a válaszokat gyorsítótárazza, hogy ritkán fusson ebbe bele.

**Hol vannak a programok?** `%LOCALAPPDATA%\Programs\RepoShelf Apps\<program>` – a program oldalán a **Mappa
megnyitása** gomb oda visz.

**Hol vannak a RepoShelf adatai?** `%LOCALAPPDATA%\RepoShelf Windows` (applista, előzmények, beállítások, napló).
Fiókot nem kér, adatot nem küld sehova; csak a GitHubhoz kapcsolódik.

**Hogyan menthetem az applistát másik gépre?** *Beállítások → Applista mentése fájlba*, majd a másik gépen *Applista
betöltése fájlból*. A betöltés semmit nem telepít, csak felveszi a programokat a listára.
