//! World links: a `--url` that may carry an invite after the certificate pin,
//! `wss://host:port/ws#sha256=<hex>&invite=<code>`.
//!
//! The fragment is `&`-separated `key=value` items. `sha256` is the
//! certificate pin and is handled by [`tv_tls::split_url`]; `invite` is read
//! here and removed, so the URL handed on (and used to connect) carries at
//! most the pin, exactly as before. `tv-tls` is shared with `tv-mcp`, which
//! does not understand invites, so the invite is parsed in tv-cli instead.

/// The fragment key of an invite code.
pub const INVITE_KEY: &str = "invite=";

/// A world URL split into what to connect to and the invite it carries.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Link {
    /// The URL to connect with: no `invite`, at most a `#sha256=<hex>` pin.
    pub url: String,
    /// The invite code, if the link had one.
    pub invite: Option<String>,
}

/// Splits `url` into the URL to connect to and its invite. A URL without a
/// fragment is returned unchanged; the pin itself is validated later, by
/// `tv_tls::split_url`.
pub fn parse(url: &str) -> Result<Link, String> {
    let Some((base, fragment)) = url.split_once('#') else {
        return Ok(Link { url: url.to_owned(), invite: None });
    };
    let (mut pin, mut invite) = (None, None);
    for item in fragment.split('&') {
        let (key, value) = item.split_once('=').unwrap_or((item, ""));
        let slot = match key.to_ascii_lowercase().as_str() {
            "sha256" => &mut pin,
            "invite" => &mut invite,
            _ => {
                return Err(format!(
                    "the URL fragment has an unknown part '{item}'; a link ends in \
                     #sha256=<certificate fingerprint> or \
                     #sha256=<certificate fingerprint>&invite=<code>"
                ));
            }
        };
        if slot.replace(value).is_some() {
            return Err(format!("the URL fragment names {} twice", key.to_ascii_lowercase()));
        }
    }
    if invite.is_some_and(str::is_empty) {
        return Err("the invite in the URL fragment is empty".into());
    }
    if invite.is_some() && pin.is_none() {
        return Err("an invite link must include the #sha256= fingerprint".into());
    }
    let url = match pin {
        Some(hex) => format!("{base}#sha256={hex}"),
        None => base.to_owned(),
    };
    Ok(Link { url, invite: invite.map(str::to_owned) })
}

#[cfg(test)]
mod tests {
    use super::*;

    const HEX: &str = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    fn ok(url: &str) -> Link {
        parse(url).unwrap()
    }

    #[test]
    fn a_url_without_a_fragment_is_unchanged() {
        assert_eq!(ok("ws://h:1/ws"), Link { url: "ws://h:1/ws".into(), invite: None });
    }

    #[test]
    fn a_pin_alone_stays_in_the_url() {
        let url = format!("wss://h:1/ws#sha256={HEX}");
        assert_eq!(ok(&url), Link { url: url.clone(), invite: None });
    }

    #[test]
    fn a_pin_and_an_invite_are_split() {
        let l = ok(&format!("wss://h:1/ws#sha256={HEX}&invite=tvinv_abc-_9"));
        assert_eq!(l.url, format!("wss://h:1/ws#sha256={HEX}"));
        assert_eq!(l.invite.as_deref(), Some("tvinv_abc-_9"));
    }

    #[test]
    fn the_order_of_the_keys_does_not_matter() {
        let l = ok(&format!("wss://h:1/ws#invite=tvinv_x&sha256={HEX}"));
        assert_eq!(l.url, format!("wss://h:1/ws#sha256={HEX}"));
        assert_eq!(l.invite.as_deref(), Some("tvinv_x"));
    }

    #[test]
    fn an_invite_without_a_pin_is_refused() {
        let e = parse("wss://h:1/ws#invite=tvinv_x").unwrap_err();
        assert_eq!(e, "an invite link must include the #sha256= fingerprint");
    }

    #[test]
    fn unknown_keys_and_repeats_are_refused() {
        for url in [
            format!("wss://h/ws#sha256={HEX}&color=red"),
            "wss://h/ws#other".to_string(),
            format!("wss://h/ws#sha256={HEX}&invite=a&invite=b"),
            format!("wss://h/ws#sha256={HEX}&sha256={HEX}"),
            format!("wss://h/ws#sha256={HEX}&"),
        ] {
            assert!(parse(&url).is_err(), "{url}");
        }
        let e = parse(&format!("wss://h/ws#sha256={HEX}&color=red")).unwrap_err();
        assert!(e.contains("color=red"), "{e}");
        assert!(parse(&format!("wss://h/ws#sha256={HEX}&invite=")).unwrap_err().contains("empty"));
    }

    #[test]
    fn the_rest_goes_through_the_normal_pin_check() {
        let l = ok(&format!("wss://h:1/ws#sha256={HEX}&invite=tvinv_x"));
        let (target, pin) = tv_tls::split_url(&l.url).unwrap();
        assert_eq!(target, "wss://h:1/ws");
        assert!(pin.is_some());
        let l = ok(&format!("ws://h:1/ws#sha256={HEX}&invite=tvinv_x"));
        assert!(tv_tls::split_url(&l.url).is_err());
    }
}
