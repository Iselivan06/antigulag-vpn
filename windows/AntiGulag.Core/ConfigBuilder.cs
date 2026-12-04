using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AntiGulag.Core.Models;

namespace AntiGulag.Core;

public static class ConfigBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static RoutingProfile GetEffectiveRoutingMode(AppSettings settings) =>
        settings.GamingMode ? RoutingProfile.BlockedOnly : settings.RoutingMode;

    private static string[] GetDirectRussiaDomains() =>
    [
        "geosite:ru-available-only-inside",
        "geosite:category-gov-ru",
        "domain:ru",
        "domain:su",
        "domain:xn--p1ai"
    ];

    private static string[] GetForcedProxyMediaDomains() =>
    [
        "geosite:youtube",
        "geosite:discord",
        "geosite:instagram",
        "geosite:facebook",
        "geosite:twitter",
        "geosite:openai"
    ];

    public static string BuildXrayConfig(ProfileItem profile, AppSettings settings)
    {
        var idleTimeout = settings.GamingMode ? 300 : 120;

        var config = new Dictionary<string, object>
        {
            ["log"] = new
            {
                loglevel = "warning"
            },
            ["stats"] = new { },
            ["api"] = new
            {
                tag = "api",
                services = new[] { "StatsService" }
            },
            ["policy"] = new
            {
                levels = new Dictionary<string, object>
                {
                    ["0"] = new
                    {
                        connIdle = idleTimeout,
                        uplinkOnly = 2,
                        downlinkOnly = 5,
                        statsUserUplink = true,
                        statsUserDownlink = true
                    }
                },
                system = new
                {
                    statsInboundUplink = true,
                    statsInboundDownlink = true,
                    statsOutboundUplink = true,
                    statsOutboundDownlink = true
                }
            },
            ["dns"] = BuildDns(profile, settings),
            ["inbounds"] = BuildInbounds(settings),
            ["outbounds"] = BuildOutbounds(profile, settings),
            ["routing"] = BuildRouting(profile, settings)
        };

        return JsonSerializer.Serialize(config, JsonOptions);
    }

    public static string BuildSingBoxTunConfig(ProfileItem profile, AppSettings settings)
    {
        var directProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "xray.exe",
            "AntiGulag.Service.exe",
            "AntiGulag.UI.exe"
        };

        var forceProxyProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var appRule in settings.AppRules.Where(r => r.IsEnabled && !string.IsNullOrWhiteSpace(r.ProcessName)))
        {
            var procName = appRule.ProcessName.Trim();
            if (string.Equals(appRule.Outbound, "proxy", StringComparison.OrdinalIgnoreCase))
            {
                forceProxyProcesses.Add(procName);
            }
            else
            {
                directProcesses.Add(procName);
            }
        }

        var routeRules = new List<object>
        {
            new
            {
                action = "sniff"
            },
            new
            {
                process_name = directProcesses.ToArray(),
                outbound = "direct"
            }
        };

        if (forceProxyProcesses.Count > 0)
        {
            routeRules.Add(new
            {
                process_name = forceProxyProcesses.ToArray(),
                outbound = "xray-force-socks"
            });
        }

        var bypassCidrs = new List<string>();
        if (IPAddress.TryParse(profile.Address, out var parsedIp))
        {
            var prefix = parsedIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32;
            bypassCidrs.Add($"{parsedIp}/{prefix}");
        }
        else if (!string.IsNullOrWhiteSpace(profile.Address))
        {
            try
            {
                foreach (var resolved in Dns.GetHostAddresses(profile.Address.Trim()))
                {
                    var prefix = resolved.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32;
                    bypassCidrs.Add($"{resolved}/{prefix}");
                }
            }
            catch
            {
            }
        }

        if (bypassCidrs.Count > 0)
        {
            routeRules.Add(new
            {
                ip_cidr = bypassCidrs.Distinct().ToArray(),
                outbound = "direct"
            });
        }

        routeRules.Add(new
        {
            port = 53,
            outbound = "xray-socks"
        });

        routeRules.Add(new
        {
            ip_is_private = true,
            outbound = "direct"
        });

        var excludedRoutes = new[]
        {
            "10.0.0.0/8",
            "172.16.0.0/12",
            "192.168.0.0/16",
            "169.254.0.0/16",
            "224.0.0.0/4",
            "255.255.255.255/32"
        };

        var tunInbound = new Dictionary<string, object>
        {
            ["type"] = "tun",
            ["tag"] = "tun-in",
            ["interface_name"] = "AntiGulagTun",
            ["address"] = new[] { "198.18.0.1/30" },
            ["mtu"] = 1400,
            ["auto_route"] = true,
            ["strict_route"] = false,
            ["stack"] = settings.GamingMode ? "mixed" : "gvisor",
            ["udp_timeout"] = settings.GamingMode ? "5m" : "1m",
            ["route_exclude_address"] = excludedRoutes
        };

        var tunConfig = new
        {
            log = new
            {
                level = "warn"
            },
            inbounds = new object[] { tunInbound },
            outbounds = new object[]
            {
                new
                {
                    type = "socks",
                    tag = "xray-socks",
                    server = "127.0.0.1",
                    server_port = settings.SocksPort,
                    version = "5"
                },
                new
                {
                    type = "socks",
                    tag = "xray-force-socks",
                    server = "127.0.0.1",
                    server_port = settings.ForceProxySocksPort,
                    version = "5"
                },
                new
                {
                    type = "direct",
                    tag = "direct"
                }
            },
            route = new
            {
                auto_detect_interface = true,
                find_process = true,
                final = "xray-socks",
                rules = routeRules
            }
        };

        return JsonSerializer.Serialize(tunConfig, JsonOptions);
    }

    private static object BuildDns(ProfileItem profile, AppSettings settings)
    {
        var effectiveMode = GetEffectiveRoutingMode(settings);
        var primaryDns = string.IsNullOrWhiteSpace(settings.CustomDns) ? "1.1.1.1" : settings.CustomDns.Trim();
        var servers = new List<object>();

        if (effectiveMode == RoutingProfile.BlockedOnly)
        {
            var proxyDnsDomains = new List<string> { "geosite:ru-blocked" };
            proxyDnsDomains.AddRange(GetForcedProxyMediaDomains());

            foreach (var rule in settings.CustomRules.Where(r => r.IsEnabled && r.Outbound == "proxy" && !IsIpOrCidr(r.Pattern)))
            {
                proxyDnsDomains.Add(rule.Pattern.Trim());
            }

            servers.Add(new
            {
                address = primaryDns,
                domains = proxyDnsDomains.Distinct().ToArray()
            });
            servers.Add("localhost");
        }
        else
        {
            var directDomains = new List<string>();
            if (!string.IsNullOrWhiteSpace(profile.Address) && !IPAddress.TryParse(profile.Address.Trim(), out _))
            {
                directDomains.Add($"domain:{profile.Address.Trim()}");
            }

            if (effectiveMode == RoutingProfile.BypassRussia)
            {
                directDomains.AddRange(GetDirectRussiaDomains());
            }

            if (directDomains.Count > 0)
            {
                servers.Add(new
                {
                    address = "localhost",
                    domains = directDomains.Distinct().ToArray()
                });
            }

            servers.Add(primaryDns);
        }

        return new
        {
            servers,
            queryStrategy = "UseIPv4"
        };
    }

    private static List<object> BuildInbounds(AppSettings settings)
    {
        var socksDestOverride = settings.GamingMode
            ? new[] { "http", "tls" }
            : new[] { "http", "tls", "quic" };

        return
        [
            new
            {
                tag = "socks-in",
                listen = "127.0.0.1",
                port = settings.SocksPort,
                protocol = "socks",
                settings = new
                {
                    auth = "noauth",
                    udp = true,
                    userLevel = 0
                },
                sniffing = new
                {
                    enabled = true,
                    destOverride = socksDestOverride,
                    routeOnly = true
                }
            },
            new
            {
                tag = "socks-force-proxy",
                listen = "127.0.0.1",
                port = settings.ForceProxySocksPort,
                protocol = "socks",
                settings = new
                {
                    auth = "noauth",
                    udp = true,
                    userLevel = 0
                }
            },
            new
            {
                tag = "http-in",
                listen = "127.0.0.1",
                port = settings.HttpPort,
                protocol = "http",
                settings = new
                {
                    userLevel = 0
                },
                sniffing = new
                {
                    enabled = true,
                    destOverride = new[] { "http", "tls" },
                    routeOnly = true
                }
            },
            new
            {
                tag = "api-in",
                listen = "127.0.0.1",
                port = settings.ApiPort,
                protocol = "dokodemo-door",
                settings = new
                {
                    address = "127.0.0.1"
                }
            }
        ];
    }

    public static string BuildProfileOutboundJson(ProfileItem profile) =>
        JsonSerializer.Serialize(BuildProxyOutbound(profile), JsonOptions);

    private static Dictionary<string, object> BuildProxyOutbound(ProfileItem profile)
    {
        var user = new Dictionary<string, object>
        {
            ["id"] = profile.Uuid,
            ["encryption"] = "none",
            ["level"] = 0
        };

        if (!string.IsNullOrWhiteSpace(profile.Flow))
        {
            user["flow"] = profile.Flow;
        }

        return new Dictionary<string, object>
        {
            ["tag"] = "proxy",
            ["protocol"] = "vless",
            ["settings"] = new
            {
                vnext = new[]
                {
                    new
                    {
                        address = profile.Address,
                        port = profile.Port,
                        users = new[] { user }
                    }
                }
            },
            ["streamSettings"] = BuildStreamSettings(profile)
        };
    }

    private static List<object> BuildOutbounds(ProfileItem profile, AppSettings settings)
    {
        var effectiveMode = GetEffectiveRoutingMode(settings);
        var proxyOutbound = BuildProxyOutbound(profile);

        var directOutbound = new
        {
            tag = "direct",
            protocol = "freedom",
            streamSettings = new
            {
                sockopt = new
                {
                    domainStrategy = "UseIPv4"
                }
            }
        };

        var dnsOutbound = new
        {
            tag = "dns-out",
            protocol = "dns"
        };

        var blockOutbound = new
        {
            tag = "block",
            protocol = "blackhole"
        };

        return effectiveMode == RoutingProfile.BlockedOnly
            ? [directOutbound, proxyOutbound, dnsOutbound, blockOutbound]
            : [proxyOutbound, directOutbound, dnsOutbound, blockOutbound];
    }

    private static Dictionary<string, object> BuildStreamSettings(ProfileItem profile)
    {
        var network = profile.Network.ToLowerInvariant();
        var security = profile.Security.ToLowerInvariant();

        var stream = new Dictionary<string, object>
        {
            ["network"] = network,
            ["security"] = security
        };

        if (security == "reality")
        {
            stream["realitySettings"] = new
            {
                show = false,
                fingerprint = string.IsNullOrWhiteSpace(profile.Fingerprint) ? "chrome" : profile.Fingerprint,
                serverName = profile.Sni,
                publicKey = profile.PublicKey,
                shortId = profile.ShortId,
                spiderX = "/"
            };
        }
        else if (security == "tls")
        {
            stream["tlsSettings"] = new
            {
                serverName = string.IsNullOrWhiteSpace(profile.Sni) ? profile.Address : profile.Sni,
                fingerprint = string.IsNullOrWhiteSpace(profile.Fingerprint) ? "chrome" : profile.Fingerprint,
                allowInsecure = false
            };
        }

        switch (network)
        {
            case "xhttp":
                object? extraObj = null;
                if (!string.IsNullOrWhiteSpace(profile.XhttpExtra))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(profile.XhttpExtra);
                        extraObj = doc.RootElement.Clone();
                    }
                    catch
                    {
                    }
                }

                stream["xhttpSettings"] = new
                {
                    path = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path,
                    host = string.IsNullOrWhiteSpace(profile.Host) ? null : profile.Host,
                    mode = string.IsNullOrWhiteSpace(profile.XhttpMode) ? "auto" : profile.XhttpMode,
                    extra = extraObj
                };
                break;

            case "ws":
                var wsHeaders = string.IsNullOrWhiteSpace(profile.Host)
                    ? null
                    : new Dictionary<string, string> { ["Host"] = profile.Host };

                stream["wsSettings"] = new
                {
                    path = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path,
                    headers = wsHeaders
                };
                break;

            case "grpc":
                stream["grpcSettings"] = new
                {
                    serviceName = profile.ServiceName,
                    multiMode = false
                };
                break;
        }

        return stream;
    }

    private static object BuildRouting(ProfileItem profile, AppSettings settings)
    {
        var effectiveMode = GetEffectiveRoutingMode(settings);
        var rules = new List<object>
        {
            new
            {
                type = "field",
                inboundTag = new[] { "api-in" },
                outboundTag = "api"
            },
            new
            {
                type = "field",
                port = 53,
                outboundTag = "dns-out"
            },
            // Весь трафик от приложений, которым задано правило «В туннель», идёт строго в proxy
            new
            {
                type = "field",
                inboundTag = new[] { "socks-force-proxy" },
                outboundTag = "proxy"
            }
        };

        if (!string.IsNullOrWhiteSpace(profile.Address) && !IPAddress.TryParse(profile.Address.Trim(), out _))
        {
            rules.Add(new
            {
                type = "field",
                domain = new[] { $"domain:{profile.Address.Trim()}" },
                outboundTag = "direct"
            });
        }

        var proxyDnsIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "1.1.1.1",
            "1.0.0.1",
            "8.8.8.8",
            "8.8.4.4"
        };
        if (IPAddress.TryParse(settings.CustomDns?.Trim(), out var customDnsIp))
        {
            proxyDnsIps.Add(customDnsIp.ToString());
        }

        rules.Add(new
        {
            type = "field",
            ip = proxyDnsIps.ToArray(),
            outboundTag = "proxy"
        });

        // 1. Фильтр рекламы (если включён)
        if (settings.GeoBlockAds)
        {
            rules.Add(new
            {
                type = "field",
                domain = new[] { "geosite:category-ads-all" },
                outboundTag = "block"
            });
        }

        // 2. Пользовательские правила (высший приоритет)
        foreach (var rule in settings.CustomRules.Where(r => r.IsEnabled && !string.IsNullOrWhiteSpace(r.Pattern)))
        {
            var pattern = rule.Pattern.Trim();
            if (IsIpOrCidr(pattern))
            {
                rules.Add(new
                {
                    type = "field",
                    ip = new[] { pattern },
                    outboundTag = rule.Outbound
                });
            }
            else
            {
                rules.Add(new
                {
                    type = "field",
                    domain = new[] { pattern },
                    outboundTag = rule.Outbound
                });
            }
        }

        // 3. Локальная сеть всегда напрямую
        rules.Add(new
        {
            type = "field",
            ip = new[] { "geoip:private", "224.0.0.0/4", "255.255.255.255/32" },
            outboundTag = "direct"
        });

        // 4. Внутренняя логика трёх глобальных профилей
        switch (effectiveMode)
        {
            case RoutingProfile.BlockedOnly:
                rules.Add(new
                {
                    type = "field",
                    domain = GetForcedProxyMediaDomains(),
                    outboundTag = "proxy"
                });
                rules.Add(new
                {
                    type = "field",
                    domain = new[] { "geosite:ru-blocked" },
                    outboundTag = "proxy"
                });
                rules.Add(new
                {
                    type = "field",
                    ip = new[] { "geoip:ru-blocked" },
                    outboundTag = "proxy"
                });
                rules.Add(new
                {
                    type = "field",
                    network = "tcp,udp",
                    outboundTag = "direct"
                });
                break;

            case RoutingProfile.BypassRussia:
                rules.Add(new
                {
                    type = "field",
                    domain = GetForcedProxyMediaDomains(),
                    outboundTag = "proxy"
                });
                rules.Add(new
                {
                    type = "field",
                    domain = GetDirectRussiaDomains(),
                    outboundTag = "direct"
                });
                rules.Add(new
                {
                    type = "field",
                    ip = new[] { "geoip:ru" },
                    outboundTag = "direct"
                });
                rules.Add(new
                {
                    type = "field",
                    network = "tcp,udp",
                    outboundTag = "proxy"
                });
                break;

            case RoutingProfile.Global:
                rules.Add(new
                {
                    type = "field",
                    network = "tcp,udp",
                    outboundTag = "proxy"
                });
                break;
        }

        return new
        {
            domainStrategy = "IPIfNonMatch",
            rules
        };
    }

    private static bool IsIpOrCidr(string value)
    {
        if (value.StartsWith("geoip:", StringComparison.OrdinalIgnoreCase))
            return true;

        var slashIdx = value.IndexOf('/');
        var ipPart = slashIdx > 0 ? value[..slashIdx] : value;
        return IPAddress.TryParse(ipPart, out _);
    }
}