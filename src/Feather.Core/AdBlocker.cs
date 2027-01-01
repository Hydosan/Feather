using System.Text.Json;

namespace Feather.Core;

/// <summary>
/// Decides which requests are ads. The list holds ad networks, ad exchanges and the trackers that
/// serve them, including every one seen on the sites Feather opens. Nothing a site needs to work is
/// on it: sign-in, captchas, consent banners, fonts and the sites' own files.
/// </summary>
public static class AdBlocker
{
    private static readonly HashSet<string> Hosts = new("""
        doubleclick.net googlesyndication.com googletagservices.com googleadservices.com adtrafficquality.google 2mdn.net imasdk.googleapis.com
        amazon-adsystem.com media.net criteo.com criteo.net pubmatic.com openx.net openxcdn.net servedbyopenx.org rubiconproject.com
        casalemedia.com indexww.com adnxs.com adsrvr.org adform.net smartadserver.com sharethrough.com 3lift.com lijit.com sonobi.com
        yieldmo.com yellowblue.io a-mo.net a-mx.com amx1.net amxrtb.com 1rx.io 360yield.com bidswitch.net contextweb.com creativecdn.com
        rtbhouse.com stackadapt.com teads.tv taboola.com outbrain.com mgid.com revcontent.com seedtag.com onetag-sys.com loopme.me
        kargo.com kueezrtb.com cootlogix.com minutemedia-prebid.com tremorhub.com fwmrm.net turn.com simpli.fi smaato.net inmobi.com
        acuityplatform.com ingage.tech nexx360.io nexverse.ai t13.io fsrv.io pubgw.yahoo.com ybp.yahoo.com ups.analytics.yahoo.com
        adtelligent.com admanmedia.com adrta.com adrtb.live adx.opera.com bidr.io bidsystem.ai blismedia.com bluevoox.com ck-ie.com
        chocolateplatform.com deepintent.com dotomi.com emxdgt.com flashtalking.com ftstatic.com gumgum.com ipredictive.com justpremium.com
        mediagotechnology.com postrelease.com presage.io richaudience.com sitescout.com smilewanted.com synacor.com trustedstack.com
        undertone.com unrulymedia.com videoamp.com vidoomy.com yieldlab.net zemanta.com ottadvisors.com streamrail.com springserve.com
        spotxchange.com connatix.com aniview.com vdo.ai primis.tech browsiprod.com
        pub.network freestar.com ezoic.net ezoic.com ezodn.com ezojs.com ezoicanalytics.com open.video adthrive.com mediavine.com raptive.com
        playwire.com snigelweb.com venatusmedia.com nitropay.com carbonads.com carbonads.net buysellads.com buysellads.net adsterra.com
        propellerads.com popads.net popcash.net exoclick.com juicyads.com hilltopads.net infolinks.com
        id5-sync.com id5-tech.io ad.gt hadronid.net liadm.com rlcdn.com crwdcntrl.net intentiq.com agkn.com tapad.com demdex.net
        quantserve.com quantcount.com optable.co ccgateway.net 33across.com dnacdn.net syncingbridge.com ad-delivery.net
        adsafeprotected.com moatads.com doubleverify.com webcontentassessor.com wurflcloud.com privacymanager.io optimise.net
        scorecardresearch.com amplitude-ads.com
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    /// <summary>Empty boxes that ads leave behind.</summary>
    private const string Boxes = """
        ins.adsbygoogle, [id^="google_ads_"], [id^="div-gpt-ad"], [data-google-query-id], [data-freestar-ad], [id^="FreeStarVideoAd"], [id^="freestar-"],
        .ezoic-ad, .ezoic-adpicker-ad, [id^="ezoic-pub-ad-placeholder"], .ezoic-floating-bottom, #ez-sticky-bar, [class*="ezoic-floating"],
        #primis-holder, .primis-player, [id^="primisPlayer"], iframe[src*="doubleclick.net"], iframe[src*="googlesyndication.com"]
        """;

    public static IReadOnlyCollection<string> AdHosts => Hosts;

    public static bool IsAd(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        for (var host = uri.Host; host.Length > 0;)
        {
            if (Hosts.Contains(host)) return true;
            var dot = host.IndexOf('.');
            if (dot < 0) return false;
            host = host[(dot + 1)..];
        }
        return false;
    }

    /// <summary>The name a site goes by in the ad switch.</summary>
    public static string SiteOf(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
    }

    /// <summary>
    /// Runs as each page opens. It hides empty ad boxes, except on sites where ads are allowed, and stops
    /// the page bouncing past its ends. A style sheet made this way also works where a site forbids added styles.
    /// </summary>
    public static string PageScript(IEnumerable<string> allowed, bool blocks = true) => $$"""
        (() => {
            if (window !== top) return;
            const allowed = {{JsonSerializer.Serialize(allowed)}};
            const sheet = new CSSStyleSheet();
            const site = location.hostname.replace(/^www\./, '');
            sheet.replaceSync('html { overscroll-behavior: none; }' + ({{(blocks ? "" : "true || ")}}allowed.includes(site) ? '' : {{JsonSerializer.Serialize(Boxes.ReplaceLineEndings(" "))}} + ' { display: none !important; }'));
            document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
        })();
        """;
}
