# Köbaserad analys för C# in-process

## Mål och jämförelse

Förbättra analysen i appens C#-motor. På det tidigare urvalet om 2 076 behandlade filer tog Rust A 140,2 s, B 25,2 s och C 20,8 s i median. På hela arkivet analyserade C 17 173 filer på 168,7 s. Det är referensvärden för Rust. Mät dagens C# separat innan implementationen. Mät analysen per pass eftersom C# kör både förhandsplan och verkställande vid godkännande. Gränssnittsbeslut om att ändra det flödet bör tas separat.

## Steg 1 – lås utgångsläget

Kör in-process-motorn på samma subset och lagring med separata resultatkataloger. Registrera tid från färdig skanning till planering, antal filer, byte, ExifTool-version och toppminne för app och barnprocesser. Spara det normaliserade manifestet. Ta med samma klassificering, datumunderlag, SHA-256, kanonisk dubblett, destinationsnamn och ordning i jämförelsen. Lägg till disponibla fixtures för Unicode, trasig metadata, okända format och stora videor.

## Steg 2 – läs upp till åtta filer per ExifTool-process

Utöka ExifToolMetadataReader med en metod för en grupp filer. Behåll IMetadataReader och dess enfilskontrakt för manifestimport och övriga anropare. Återanvänd ExifToolProcess.CreateStartInfo, samma taggar och befintlig tolkning av datum och dimensioner. Separera tolkningen av en JSON-rad från körningen av processen. Bygg först FileSystemMetadataReader-underlag per fil. Slå upp varje svar med SourceFile och plattformens sökvägsjämförelse, även när rader saknas eller kommer i annan ordning. Behåll giltiga rader vid partiella fel. Försök enskilt för saknade eller trasiga rader och bevara dagens reservvärden när försöket misslyckas. Vid saknad binär ska gruppen kunna falla tillbaka utan åtta likadana startförsök. Vid avbrott, avsluta barnprocessen och invänta att strömmarna stängs.

## Steg 3 – byt batchbarriären mot ett begränsat flöde

PreprocessingAnalyzer äger två begränsade System.Threading.Channels med FullMode.Wait. Gruppera den befintliga filtrerade skanningslistan i stabila intervall om åtta. Börja med W = min(4, resurser.Workers()), minst en arbetare, och plats för 2 × W grupper i vardera kön. Producenten skickar startindex och antal. Varje långlivad arbetare klassificerar och hashar gruppens filer med befintliga tjänster, läser gruppens metadata och skickar index samt analyserade poster till svarskön. Ingen inre parallellitet behövs i första versionen.

Starta mottagare, producent och arbetare samtidigt utanför UI-tråden. En mottagare placerar resultaten i den förallokerade arrayen med startindex, räknar färdiga filer och anropar progress högst en gång per grupp. Progress ska visa antal faktiskt färdiga filer även om tidigare index återstår. Först när samtliga platser fyllts går kontrollen vidare till OutputPlanner. Behåll argument och återanrop som in-process-runnern använder där det går.

## Steg 4 – avbrott och fel

Använd en länkad CancellationTokenSource för hela analysen. Producenten stänger jobbkanalen i finally. En samordnare stänger svarskanalen när alla arbetare avslutats. Vid fel i någon uppgift, inklusive mottagarens återanrop, avbryt övriga direkt så att inga läsare eller skrivare väntar på full eller tom kanal. Invänta alla startade uppgifter och bevara ursprungligt fel. Ett metadatafel för en enskild fil ska följa dagens reservväg. Ett hash- eller läsfel som gör planen ogiltig ska avbryta analysen innan manifest eller kopior skrivs.

## Steg 5 – verifiering och beslut

- Kör PreprocessingAnalyzerTests med fördröjd första grupp, blandade storlekar, 0, 1, 8, 9 och fler än två köers kapacitet. Kontrollera SHA-256, resultatordning, framsteg och högst W samtidiga metadataanrop.
- Använd en styrbar ExifTool-testprocess för omkastade svar, partiellt fel, trasig JSON, blockerad process och avbrott. Testa också med verklig ExifTool och Unicode-sökvägar. Tvinga fulla köer vid fel och verifiera att alla uppgifter och barnprocesser avslutas inom testets tidsgräns.
- Kör integrationstester via appens riktiga in-process-runner för dry-run, godkänd plan, ändrad källa och verifierad kopia. Jämför samtliga relevanta manifestfält med C#-baslinjen. Kör projektets photoarchive-verify-rutin.
- Mät C# före ändringen, efter enbart gruppanrop och efter köinförandet, tre gånger vardera i roterad ordning på samma maskin. Registrera median, spridning, samtidiga barnprocesser, minne och väntetid på respektive kanal. Bekräfta vinnaren med en full körning. Bedöm analys och total körning separat.
- Implementera gruppanrop och köer i varsin commit så att vinsten och eventuella regressioner går att knyta till rätt ändring. Kopiering, SQLite och miniatyrgenerering ligger i senare faser och behöver egna mätningar för att motivera ändringar.
