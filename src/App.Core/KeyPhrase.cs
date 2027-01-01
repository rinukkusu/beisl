using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace App.Core;

/// <summary>
/// Schlüssel zum Abtippen: "flinker-blauer-dachs-4821". Erraten lässt er sich trotzdem nicht so schnell,
/// dafür sorgen die Ziffern, die Länge der Listen und die Obergrenze für Versuche beim Anbieter.
/// </summary>
public static partial class KeyPhrase
{
    // Alles männlich, damit es zusammenpasst, und ohne Umlaute, damit es auf jeder Tastatur geht.
    internal static readonly string[] Adjectives = Words("""
        absurder achtsamer agiler akkurater aktiver alberner alter amtlicher analoger anmutiger antiker apricotfarbener artiger aufgeweckter
        ausgeschlafener autarker banaler barocker bedachter begabter beherzter behutsamer bekannter beliebter bequemer beredter bereiter bescheidener
        besonnener bester bewegter biederer bissiger blanker blasser blauer blitzender blonder blumiger bockiger bodenloser borstiger brauner braver
        breiter brillanter brummiger bunter chaotischer charmanter cleverer cooler dankbarer defekter deftiger derber dezenter dicker digitaler
        diskreter doppelter dorniger drahtiger dramatischer dreifacher dreister drolliger duftender dufter dunkler dynamischer echter eckiger edler
        ehrlicher eifriger eigener eiliger einfacher einsamer eisiger eitler eleganter elektrischer emsiger enger entspannter erdiger erhabener
        ernster erster ewiger exakter exotischer fabelhafter fader fairer famoser fantastischer farbiger fauler feierlicher feiner fescher fester
        feuriger fideler filigraner finsterer fitter flacher flatternder flauschiger flexibler flinker flotter fluffiger forscher frecher freier
        freundlicher friedlicher frischer froher frommer frostiger fruchtiger funkelnder galanter ganzer garstiger geduldiger gefleckter geheimer
        gelassener gelber gelehrter geliebter genauer genialer gerader geringelter gescheiter geschickter gestreifter gesunder getarnter gewaltiger
        gewitzter giftiger glatter goldener grandioser grantiger grauer griffiger grimmiger grober grosser guter haariger halber harmloser harter
        hastiger heimlicher heiserer heiterer heller herber herzlicher hilfreicher hochnobler hoher hohler holpriger holziger honigfarbener
        humorvoller hungriger idealer idyllischer innerer intensiver ironischer jazziger jovialer jubelnder junger kalter kantiger karierter kariger
        kauziger kecker kerngesunder kerniger keuscher klarer klassischer klebriger kleiner klobiger kluger knackiger knallroter knapper knarzender
        kniffliger knorriger knubbeliger knuspriger komischer kompakter konfuser kosmischer kostbarer kratziger krauser kreativer kristallener krummer
        kugeliger kulanter kultiger kupferner kurioser kurzer lachender langer launiger lauter lauwarmer lebhafter leckerer lediger legerer leichter
        leiser letzter lieber lilafarbener lockerer lockiger logischer loser loyaler luftiger lustiger magischer malziger maritimer markanter massiver
        matter mediterraner milder mobiler moderner molliger moosiger mopsiger motivierter munterer musischer mutiger mystischer nahrhafter nasser
        nebliger netter neuer neutraler nickender niedlicher nobler nomadischer nordischer normaler nostalgischer notorischer offener optimaler
        orangener ordentlicher origineller ovaler paradiesischer patenter pausbackiger peinlicher pelziger perfekter pfiffiger pfundiger pikanter
        pinker plumper poetischer polarer polierter positiver praktischer prallender prominenter prompter prunkvoller pulsierender pummeliger
        punktierter purer quadratischer quakender quirliger rabiater raffinierter rarer rasanter rasender rastloser ratloser rauchiger rauer
        rebellischer redlicher reifer reiner reisender resoluter rhythmischer riesiger robuster rollender romantischer rosiger rostiger roter ruhiger
        runder ruppiger rustikaler sachter saftiger salziger samtiger sandiger sanfter satter sauberer saurer schallender scharfer schattiger scheuer
        schicker schlanker schlauer schlichter schmaler schneller schnittiger schnurrender schriller schroffer schwarzer schwebender schwerer seidener
        seltener seltsamer sicherer silberner singender smarter solider sonniger sorgloser spannender sparsamer spitzer spontaner sportlicher
        spritziger stabiler stacheliger stahlblauer starker stattlicher staubiger steiler steinerner steter stiller stolzer strahlender strammer
        strenger struppiger stumpfer sturer sumpfiger suspekter tanzender tapferer taubengrauer technischer temperamentvoller tiefer toller tosender
        tragbarer treuer trockener tropischer trotziger turbulenter unartiger unbekannter uralter urbaner vager verdutzter verliebter vernarrter
        verschmitzter verspielter vertrauter verwegener violetter virtuoser vitaler voller vornehmer wacher wackeliger wackerer wahrer warmer
        wasserblauer weicher weiser weiter welker wendiger wertvoller wichtiger wilder williger windiger winkender winziger witziger wohliger wolkiger
        wuchtiger wunderbarer wuscheliger zackiger zahmer zappeliger zarter zeitloser zentraler zerzauster ziviler zorniger zotteliger zufriedener
        zugiger zweiter
        """);

    internal static readonly string[] Nouns = Words("""
        aal abend absatz acker adler affe akkord aktenschrank alarm albatros alligator almdudler amboss ameisenkuchen amethyst ampelmann anhang anker
        anorak apfel apfelbaum apfelstrudel apparat april architekt arm asteroid astronaut atlas auerhahn aufzug august ausflug automat bach backofen
        bagger bahnhof balkon ball ballon bambus barsch bart bass bauer baum becher berg bernstein besen biber bierdeckel bildschirm birnbaum bison
        blitz blumenkohl blumentopf bogen bohrer boiler bonbon bote brezelstand brief briefkasten brocken brokkoli brotkorb brunnen buchfink buchsbaum
        buntspecht burgherr bus busfahrer bussard cellist champignon computer container cowboy dachboden dachs dackel dampfer daumen deckel degen
        delfin detektiv diamant dirigent diwan docht dodo dolch domino donner donut dorsch drache drachen draht drucker dschungel dudelsack eber
        edelstein efeu eichelhahn eimer eisberg elch elefant ellbogen enzian erker esel eukalyptus express faden fahrstuhl falke falter farn fasan
        fasching feldhase fels fenchel fernseher feuerstein filzhut finger fink fisch fischer fischotter flamingo fleck flieder floh flohmarkt
        flugsaurier fluss freitag frosch fuchs funke funkturm garten gaukler gecko geier geiger geist gepard gipfel gitarrist gletscher globus gong
        gorilla granit grashalm greif grill gugelhupf gurkensalat hafen hagel hahn hai hammer hamster handschuh hase haselstrauch hecht heinzelmann
        herbst hering hermelin heuhaufen himmel hirsch hirte hocker hof honig honigdachs hopfen hornist hummer hund husky hut igel iltis imker ingwer
        jaguar jahrmarkt januar jongleur juli juni juwelier kabeljau kaffee kahn kaiser kaiserschmarrn kaktus kamin kanal kanister karpfen karren
        karton kastanienbaum kasten kater kauz kegel keks keller kern kessel kiefernzapfen kiesel kiosk kirschbaum klee klempner klettverschluss knauf
        knoblauch knopf knoten koala kobold koch koffer kohlrabi kolibri komet kompass konditor kondor korb korken korridor kosmonaut krake kran
        kranich kranz krapfen kreis kreisel krieger krug kuchen kugelfisch kugelschreiber kutter lachs laden lampion landwirt laser lauch lavendel
        leguan leopard leuchtturm lippenstift lotse lotus luchs luftballon lurch magier magnet mai maler mammut mandelbaum mantel marabu marder
        marienhof marillenbaum marmor marsch matrose maulwurf mechaniker meister meteor milan mittwoch mohn molch monat mond montag mop mops morgen
        motor muffin mungo musiker muskat nachbar nachmittag nachtfalter nagel narwal nebel neumond norden november nugat oktober oktopus oleander
        olivenbaum omnibus opal orkan oststern otter ozean ozelot palast panda panther papagei papierflieger paprika papyrus parkplatz pavian pegel
        pelikan pfad pfau pfeffer pfeil pfirsich pflock pianist pilger pilot pilz pinguin pinsel pirat planet pokal polarfuchs polarstern postbote
        prinz professor propeller pudding pudel pullover puma punsch quark quarz querkopf rabe radiergummi radler rahmen ranzen rasen raumfahrer
        regenbogen regenschirm regenwurm reiher reis reiter rettich riese ring ritter roboter rochen roggen roller rosenkohl rosmarin rotfuchs rubin
        rucksack saal saft salamander salat salbei samowar samstag sand sandstein saphir satellit sattel schal schatten schatz schauspieler schemel
        schimmel schinken schirm schlitten schlosser schmetterling schmied schnabel schnee schneemann schneider schornstein schrank schreiner schuh
        schwamm schwan schwarm schweif seehund seeigel seemann seestern sekt senf september sessel silvester skorpion smaragd sommer sonntag spargel
        spatz specht speer spiegel spielmann spinat sprudel stachel stamm star staubsauger stein steinbock steinpilz stern steuermann stiefel stier
        stift stoff storch strand strandkorb strauch strauss streusel strohhalm strom strudel strumpf stuhl sturm tag taifun tango tanker tannenbaum
        tannenzapfen tapir taucher tee teller teppich thron thunfisch thymian tiger tintenfisch tisch toast toaster topf topfen tornado traktor traum
        trecker trichter troll trommler tropfen tukan tunnel turban turm turmfalke turnschuh uhrmacher uhu umhang urlaub urwald vampir ventilator
        vogel vollmond vorhang vulkan wacholder wagen wal wald waldkauz walnussbaum walzer wanderer warmduscher wasserfall wecker weg weiher wein
        weizen wellensittich werkzeugkasten westen widder wind winter wipfel wirbelwind wirt wolf wombat wurm wuschel yak zahn zander zapfen zauberer
        zaun zebrafink zeisig zettel ziegel ziegenbart zimt zirkus zitteraal zoo zopf zucker zug zweig zwerg zwieback zylinder
        """);

    public static string Create() =>
        $"{string.Join('-', RandomNumberGenerator.GetItems<string>(Adjectives, 2))}-{RandomNumberGenerator.GetItems<string>(Nouns, 1)[0]}-{RandomNumberGenerator.GetInt32(10_000):0000}";

    /// <summary>Verzeiht, was beim Abtippen passiert: Leerzeichen statt Bindestrichen und große Anfangsbuchstaben.</summary>
    public static string Tidy(string text)
    {
        var key = string.Join('-', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Shape().IsMatch(key) ? key.ToLowerInvariant() : key;
    }

    private static string[] Words(string list) => list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex(@"\A[A-Za-z]+-[A-Za-z]+-[A-Za-z]+-[0-9]{4}\z")]
    private static partial Regex Shape();
}
