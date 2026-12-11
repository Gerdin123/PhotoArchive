# UX-granskning av PhotoArchive

**Överlämning till utvecklingsteamet · 11 december 2026**

Börja med tre beslut där användaren behöver kunna förutse följden av ett klick. Vid start behöver personen veta om ett arkiv öppnas eller ska byggas om. Vid granskning av kopieringsplanen behöver det gå att se vart filerna hamnar. I bildredigeraren behöver det framgå när en rättelse är sparad i arkivet och när en fil faktiskt skrivs.

Underlaget är en heuristisk expertgranskning av projektets Avalonia-vyer och nio versionshanterade skärmbilder med testdata. Bilderna visar specifika tillstånd. Konsekvenserna nedan är bedömningar, inte uppmätta användarfel. Ingen interaktiv session, skärmläsarmätning eller användarstudie ingår. Länkarna vid varje punkt leder till underlag för att återskapa läget.

## Första leveransen – förutsägbara arkivåtgärder

### 1. Ge startknappen ett mål

**Observation.** Samma ”Start” står under sökvägar, motorval och en kryssruta för att kasta tidigare resultat. Den som bara vill öppna sitt arkiv måste tolka en teknisk inställning med potentiellt stora konsekvenser. [Startbild](../tests/PhotoArchive.Gui.Tests/Snapshots/setup-selection.png) · [SetupPage](../src/PhotoArchive.App/Review/Pages/SetupPage.axaml)

**Ändring.** Låt knappen beskriva nästa steg utifrån validerat arkivläge, exempelvis ”Öppna arkiv” eller ”Förhandsgranska kopiering”. Samla motorval och ombyggnad under avancerade alternativ. Visa vald databas och vilka hanterade mappar som berörs när ombyggnad väljs. Så länge databasens tillstånd är okänt ska knappen beskriva kontrollsteget.

**Godkänt när** ett befintligt arkiv och en tom databas leder till varsin korrekt benämnd åtgärd. Prova även oläsbar databas och överlappande mappar. Ett valideringsfel ska peka ut vad användaren behöver rätta. En ombyggnad ska fortfarande passera befintliga skydd.

### 2. Gör kopieringsplanen läsbar som ett beslut

**Observation.** Exempelplanen visar två långa sökvägar under varandra utan etiketter. Samtidigt upptar väntetid och okänd ETA plats ovanför filerna medan appen väntar på användarens beslut. [Kopieringsplan](../tests/PhotoArchive.Gui.Tests/Snapshots/setup-plan.png) · [SetupPage](../src/PhotoArchive.App/Review/Pages/SetupPage.axaml)

**Ändring.** Placera antal planerade kopior och målrot direkt före listan. Märk varje par ”Källa” och ”Planerad kopia”. Visa avvikande namn vid kollisioner tillsammans med berörd fil. Låt hela sökvägen gå att läsa och kopiera. Visa tidsuppskattning under pågående arbete. Hämta alla uppgifter från den plan användaren faktiskt godkänner.

**Godkänt när** granskaren kan identifiera målfilen för två original med samma namn, även i smalt fönster. Antalet ska stämma med hela planen även om vyn bara visar ett urval. Att gå tillbaka ska aldrig starta kopieringen.

### 3. Ge arkivets sparåtgärder företräde i bildredigeraren

**Observation.** ”Save Date” är en liten neutral knapp medan ”Write XMP sidecar” är panelens enda breda accentknapp. Det inbjuder till ett extra filskrivningssteg när användarens uppgift bara är att rätta datumet. Bekräftelsen för inbäddning beskriver säkerhetskopian men identifierar målet som ”this managed JPEG”. [Redigerare](../tests/PhotoArchive.Gui.Tests/Snapshots/edit-wide.png) · [Bekräftelse](../tests/PhotoArchive.Gui.Tests/Snapshots/edit-confirmation.png) · [EditPage](../src/PhotoArchive.App/Review/Pages/EditPage.axaml)

**Ändring.** Behåll sparknappen intill respektive redigerat fält. Visa ”Datum sparat i arkivet” intill datumet efter lyckad lagring. Samla XMP och inbäddning under ”Exportera sparade metadata”, med XMP först. Visa den hanterade kopians sökväg i bekräftelsen för inbäddning. Om ett fält innehåller ett osparat värde ska det framgå vilket värde exporten använder.

**Godkänt när** en datumrättelse kan sparas och återläsas utan export. Prova med ett därefter ändrat, osparat datum och kontrollera att exportens beskrivning motsvarar det sparade värdet. Avbruten inbäddning ska behålla utkastet. Använd disponibla testkopior.

## Andra leveransen – söka och granska många bilder

### 4. Förklara vilket datum resultatlistan använder

**Observation.** Med 2020-02-30 i startfältet säger felet att formatet ska vara yyyy-MM-dd. Formatet stämmer redan. Filterbrickan visar samtidigt det tidigare datumet 2020-01-02. [Datumfel](../tests/PhotoArchive.Gui.Tests/Snapshots/home-date-error.png) · [HomePage](../src/PhotoArchive.App/Review/Pages/HomePage.axaml)

**Ändring.** Placera felet vid aktuellt fält. Skilj mellan fel format, obefintlig kalenderdag och slutdatum före startdatum. Skriv exempelvis ”Februari 2020 har 29 dagar” eller ”Ange ett giltigt kalenderdatum”. Säg vid träffantalet att senaste giltiga intervall fortfarande visas.

**Godkänt när** 2020-02-30 ger kalenderfel, 2020-02-29 accepteras och ett omvänt intervall förklaras. Efter rättning ska fält, brickor och träffar visa samma tillämpade intervall. Behåll inklusivt slutdatum.

### 5. Ge bilderna utrymme när fönstret är smalt

**Observation.** I referensen på 720 pixlars bredd börjar första bildkortet omkring 685 pixlar ned. Två olika grupper i filterflikarna heter dessutom ”Advanced filters”, trots att den ena gäller datum och den andra bland annat dubbletter. [Smal arkivvy](../tests/PhotoArchive.Gui.Tests/Snapshots/home-narrow.png) · [HomePage](../src/PhotoArchive.App/Review/Pages/HomePage.axaml)

**Ändring.** Behåll sökrutan, träffantalet och en knapp ”Filter (antal)” ovanför bilderna i kompakt läge. Låt användaren fälla ut övriga val. Döp grupperna till ”Datumintervall” respektive ”Dubbletter och dolda filer”. Bevara aktivt urval och ett uttryckligen valt öppet panelläge när användaren återvänder från en bild.

**Godkänt när** ett helt första bildkort syns vid 720 × 820 med filterpanelen infälld och referensens två filter. Båda kan identifieras och tas bort var för sig. Ge varje borttagningsknapp ett tillgängligt namn, exempelvis ”Ta bort filtret År 2020”, och testa med tangentbord.

### 6. Gör arkivövergripande taggsammanslagning entydig

**Observation.** Bekräftelsen visar ”Family”, ”Gathering” och ”Event” på separata rader. För att avgöra vilken tagg som överlever behöver användaren gå tillbaka till formulärets fält. Slutknappen heter ”Confirm tag change”. [Sammanslagning](../tests/PhotoArchive.Gui.Tests/Snapshots/edit-tags-merge.png) · [TagManagerControl](../src/PhotoArchive.App/Review/Controls/TagManagerControl.axaml)

**Ändring.** Skriv en konkret följd med de valda värdena, exempelvis ”Family ersätts med Gathering på alla berörda bilder. Gathering behåller typen Händelse.” Använd ”Slå ihop taggar” för slutsteget. Bygg texten från en lokaliserad mall som kan använda olika ordföljd.

**Godkänt när** teamet kan byta plats på källa och mål och se meningen ändra riktning och slutlig typ. Prova två taggar av olika typ på svenska och engelska samt en bild som redan har båda. Avbryt ska återföra fokus till sammanslagningen.

### 7. Skilj filåtgärder från dubblettbedömning

**Observation.** ”Delete” står direkt till höger om ”Mark Duplicate”, under väljaren för dubblettens huvudbild. Placeringen gör det oklart om borttagning gäller bilden som granskas eller kandidaten i väljaren. [Redigerare](../tests/PhotoArchive.Gui.Tests/Snapshots/edit-wide.png) · [EditPage](../src/PhotoArchive.App/Review/Pages/EditPage.axaml)

**Ändring.** Låt dubblettgruppen avslutas med ”Markera som dubblett”. Placera borttagning och återställning intill den aktuella filens identitet. Beskriv följden utifrån filens läge, exempelvis att en post med endast original döljs i arkivet eller att en säker hanterad kopia flyttas till Deleted.

**Godkänt när** en vald kandidat med annat filnamn aldrig presenteras som mål för borttagning av aktuell bild. Kontrollera båda fillägena och återställning med disponibla kopior. Likhetsförslag ska fortsätta kräva ett manuellt beslut.

## Tredje leveransen – tydligare tillstånd i sekundära flöden

### 8. Gör videons uppspelningsåtgärd synlig vid tidslinjen

**Observation.** Startbilden visar en posteryta, ett dragreglage och instruktionen ”Click video to play or pause” under reglaget. Den synliga åtgärden beskrivs alltså som en musgest. [Videons startläge](../tests/PhotoArchive.Gui.Tests/Snapshots/video-poster.png) · [VideoPlayerControl](../src/PhotoArchive.App/Review/Controls/VideoPlayerControl.axaml)

**Ändring.** Lägg en fokuserbar knapp vid tidslinjen med tillståndstexterna ”Spela”, ”Pausa”, ”Spela igen” och, vid uppspelningsfel, ”Försök igen”. Behåll klick på själva videoytan och låt transportkontrollerna ligga utanför bilden.

**Godkänt när** användaren kan starta, pausa och spela om med enbart tangentbordet. Knapptexten ska även följa tillståndet efter klick på videon, naturligt slut och byte av fil.

### 9. Förenkla beslutet inför omstart

**Observation.** I uppdateringens bekräftelseläge samsas tre inaktiva åtgärder och en fylld förloppsindikator med ”Starta om och installera”, ”Inte nu” och ”Stäng”. Två olika vägar bort från samma beslut konkurrerar om uppmärksamheten. [Svensk uppdateringsdialog](../tests/PhotoArchive.Gui.Tests/Snapshots/updates-sv-confirm.png) · [UpdatesWindow](../src/PhotoArchive.App/Review/Shell/UpdatesWindow.axaml)

**Ändring.** Ge bekräftelsesteget en egen kompakt vy med målversionen, informationen om öppna ändringar och de två besluten. Låt ”Inte nu” återgå till läget med hämtad uppdatering och placera fokus på installationsknappen där.

**Godkänt när** inga hämtningskontroller visas under beslutet, ”Inte nu” lämnar arkiv och redigeringsutkast intakta och en ny öppning visar rätt målversion på båda språken.

## Verifiering vid genomförande

Använd samma testarkiv före och efter ändring. Kör berörda GUI-fall på svenska och engelska, i bred och smal layout. Granska nya skärmbilder innan referenser byts ut. För fokus, tangentbord och effekter på filer krävs interaktionstester utöver bilderna. Följ projektets [UI-kontrakt](ui-guidelines.md) och [GUI-verifiering](gui-regression-tests.md).

Låt därefter en person som inte sett ändringarna öppna ett befintligt arkiv, rätta ett bilddatum och slå ihop två taggar. Be personen före varje avgörande klick ange vad som kommer att ändras och var. Anteckna det första steget där förväntan avviker från utfallet. Det ger teamet ett konkret underlag för nästa iteration.
