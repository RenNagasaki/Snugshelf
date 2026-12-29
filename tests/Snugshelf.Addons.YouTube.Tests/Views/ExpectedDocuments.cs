namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>
/// The German documents of the built-in views before the addon as this addon builds them: without what the host adds
/// afterwards (labels, <c>view</c>, accent, <c>user-language</c>) and with the routes of the addon.
/// </summary>
internal static class ExpectedDocuments
{
    private const string VideoCard = """
        {
          "type": "stack",
          "v": 1,
          "props": {"axis": "vertical"},
          "children": [
            {
              "type": "itemCard",
              "v": 1,
              "props": {
                "title": {"$bind": "title"},
                "subtitle": {"$bind": "labels.subtitle"},
                "image": {"$bind": "view.poster"},
                "watched": {"$bind": "watched"},
                "style": "landscape"
              },
              "action": {
                "type": "engine",
                "engine": "youtube-embed",
                "params": {"videoId": {"$bind": "videoId"}, "libraryId": "0193d0a0-0000-7000-8000-0000000000f1", "from": "<from>"}
              },
              "a11y": {"label": "Abspielen"}
            },
            {
              "type": "button",
              "v": 1,
              "props": {"label": "Gesehen", "icon": "check", "style": "plain"},
              "action": {
                "type": "toggle",
                "bind": "watched",
                "on": {
                  "type": "call",
                  "operation": "setYouTubeVideoState",
                  "method": "PUT",
                  "url": {"$bind": "view.actions.watched.url"},
                  "body": {"watched": {"$bind": "view.actions.watched.body.watched"}}
                },
                "off": {
                  "type": "call",
                  "operation": "setYouTubeVideoState",
                  "method": "PUT",
                  "url": {"$bind": "view.actions.unwatched.url"},
                  "body": {"watched": {"$bind": "view.actions.unwatched.body.watched"}}
                }
              },
              "a11y": {"label": "Gesehen"}
            }
          ]
        }
        """;

    public static readonly string Library = Fill("""
        {
          "format": 1,
          "route": "library/0193d0a0-0000-7000-8000-0000000000f1",
          "title": "My videos",
          "lang": "de",
          "kind": "page",
          "redirect": null,
          "appearance": {"backdrop": null},
          "sections": [
            {
              "id": "subscriptions",
              "title": "Abos",
              "block": {
                "type": "hubRow",
                "v": 1,
                "item": {
                  "type": "stack",
                  "v": 1,
                  "props": {"axis": "vertical"},
                  "children": [
                    {
                      "type": "itemCard",
                      "v": 1,
                      "props": {"title": {"$bind": "title"}, "image": {"$bind": "view.poster"}, "style": "square"},
                      "action": {"type": "navigate", "route": {"$bind": "view.route"}}
                    },
                    {
                      "type": "button",
                      "v": 1,
                      "props": {"label": "Glocke", "icon": "bell-ring", "style": "plain"},
                      "action": {
                        "type": "toggle",
                        "bind": "bell",
                        "on": {
                          "type": "call",
                          "operation": "setYouTubeChannelBell",
                          "method": "PUT",
                          "url": {"$bind": "view.actions.bellOn.url"},
                          "body": {"on": {"$bind": "view.actions.bellOn.body.on"}}
                        },
                        "off": {
                          "type": "call",
                          "operation": "setYouTubeChannelBell",
                          "method": "PUT",
                          "url": {"$bind": "view.actions.bellOff.url"},
                          "body": {"on": {"$bind": "view.actions.bellOff.body.on"}}
                        }
                      },
                      "a11y": {"label": "Glocke"}
                    }
                  ]
                }
              },
              "data": {
                "model": "YouTubeSubscriptionView",
                "items": [
                  {
                    "channelId": "UCaaaaaaaaaaaaaaaaaaaaaa",
                    "title": "Kochkanal",
                    "thumbUrl": "https://yt3.ggpht.com/UCaaaaaaaaaaaaaaaaaaaaaa",
                    "bell": true
                  }
                ],
                "source": {
                  "operation": "listYouTubeSubscriptions",
                  "url": "/api/v1/youtube/libraries/0193d0a0-0000-7000-8000-0000000000f1/channels",
                  "next": null,
                  "etag": null
                }
              },
              "empty": {"type": "emptyState", "v": 1, "props": {"title": "Dein YouTube-Konto hat keine Abos."}},
              "a11y": {"heading": 2}
            },
            {
              "id": "videos",
              "title": "Neue Videos",
              "block": {
                "type": "posterGrid",
                "v": 1,
                "item": <videos>
              },
              "data": {
                "model": "YouTubeVideoView",
                "items": [
                  {
                    "videoId": "vidAAAAAAA1",
                    "title": "Pasta",
                    "channelId": "UCaaaaaaaaaaaaaaaaaaaaaa",
                    "channelTitle": "Kochkanal",
                    "publishedAt": "2026-12-12T20:00:00+00:00",
                    "thumbUrl": "https://i.ytimg.com/vi/vidAAAAAAA1/hqdefault.jpg",
                    "watched": false,
                    "positionSeconds": null,
                    "position": null,
                    "durationSeconds": null
                  },
                  {
                    "videoId": "vidAAAAAAA2",
                    "title": "Brot",
                    "channelId": "UCaaaaaaaaaaaaaaaaaaaaaa",
                    "channelTitle": "Kochkanal",
                    "publishedAt": "2026-12-11T20:00:00+00:00",
                    "thumbUrl": "https://i.ytimg.com/vi/vidAAAAAAA2/hqdefault.jpg",
                    "watched": false,
                    "positionSeconds": null,
                    "position": null,
                    "durationSeconds": null
                  }
                ],
                "source": {
                  "operation": "listYouTubeVideos",
                  "url": "/api/v1/youtube/libraries/0193d0a0-0000-7000-8000-0000000000f1/videos?limit=30",
                  "next": null,
                  "etag": null
                }
              },
              "staleOn": ["library-changed:0193d0a0-0000-7000-8000-0000000000f1"],
              "empty": {"type": "emptyState", "v": 1, "props": {"title": "Keine neuen Videos."}},
              "a11y": {"heading": 2}
            },
            {
              "id": "playlists",
              "title": "Playlists",
              "block": {
                "type": "hubRow",
                "v": 1,
                "item": {
                  "type": "itemCard",
                  "v": 1,
                  "props": {"title": {"$bind": "title"}, "image": {"$bind": "view.poster"}, "style": "landscape"},
                  "action": {"type": "navigate", "route": {"$bind": "view.route"}}
                }
              },
              "data": {
                "model": "YouTubePlaylistSummary",
                "items": [{"playlistId": "PLmine", "title": "Sp\u00e4ter", "thumbUrl": null, "itemCount": 1}],
                "source": {
                  "operation": "listYouTubePlaylists",
                  "url": "/api/v1/youtube/libraries/0193d0a0-0000-7000-8000-0000000000f1/playlists",
                  "next": null,
                  "etag": null
                }
              },
              "empty": {"type": "emptyState", "v": 1, "props": {"title": "Du hast keine Playlists auf YouTube."}},
              "a11y": {"heading": 2}
            }
          ],
          "toolbar": []
        }
        """, "feed");

    public static readonly string Channel = Fill("""
        {
          "format": 1,
          "route": "addon/snugshelf.youtube/library/0193d0a0-0000-7000-8000-0000000000f1/channel/UCaaaaaaaaaaaaaaaaaaaaaa",
          "title": "Kochkanal",
          "lang": "de",
          "kind": "page",
          "redirect": null,
          "appearance": {"backdrop": null},
          "sections": [
            {
              "id": "uploads",
              "title": "Videos",
              "block": {
                "type": "posterGrid",
                "v": 1,
                "item": <videos>
              },
              "data": {
                "model": "YouTubeVideoView",
                "items": [
                  {
                    "videoId": "vidAAAAAAA1",
                    "title": "Pasta",
                    "channelId": "UCaaaaaaaaaaaaaaaaaaaaaa",
                    "channelTitle": "Kochkanal",
                    "publishedAt": "2026-12-12T20:00:00+00:00",
                    "thumbUrl": "https://i.ytimg.com/vi/vidAAAAAAA1/hqdefault.jpg",
                    "watched": false,
                    "positionSeconds": null,
                    "position": null,
                    "durationSeconds": null
                  }
                ],
                "source": {
                  "operation": "listYouTubeChannelUploads",
                  "url": "/api/v1/youtube/libraries/0193d0a0-0000-7000-8000-0000000000f1/channels/UCaaaaaaaaaaaaaaaaaaaaaa/videos",
                  "next": null,
                  "etag": null
                }
              },
              "staleOn": ["library-changed:0193d0a0-0000-7000-8000-0000000000f1"],
              "empty": {"type": "emptyState", "v": 1, "props": {"title": "Dieser Kanal hat keine Videos."}},
              "a11y": {"heading": 2}
            }
          ],
          "toolbar": []
        }
        """, "channel:UCaaaaaaaaaaaaaaaaaaaaaa");

    public static readonly string Playlist = Fill("""
        {
          "format": 1,
          "route": "addon/snugshelf.youtube/library/0193d0a0-0000-7000-8000-0000000000f1/playlist/PLmine",
          "title": "Sp\u00e4ter",
          "lang": "de",
          "kind": "page",
          "redirect": null,
          "appearance": {"backdrop": null},
          "sections": [
            {
              "id": "entries",
              "title": "Videos",
              "block": {
                "type": "list",
                "v": 1,
                "item": <videos>
              },
              "data": {
                "model": "YouTubeVideoView",
                "items": [
                  {
                    "videoId": "vidAAAAAAA1",
                    "title": "Pasta",
                    "channelId": "UCownerownerownerownerow",
                    "channelTitle": "Owner",
                    "publishedAt": "2026-12-13T20:00:00+00:00",
                    "thumbUrl": "https://i.ytimg.com/vi/vidAAAAAAA1/hqdefault.jpg",
                    "watched": false,
                    "positionSeconds": null,
                    "position": 0,
                    "durationSeconds": null
                  }
                ],
                "source": {
                  "operation": "getYouTubePlaylist",
                  "url": "/api/v1/youtube/libraries/0193d0a0-0000-7000-8000-0000000000f1/playlists/PLmine",
                  "next": null,
                  "etag": null
                }
              },
              "empty": {"type": "emptyState", "v": 1, "props": {"title": "Diese Playlist hat keine abspielbaren Videos."}},
              "a11y": {"heading": 2}
            }
          ],
          "toolbar": []
        }
        """, "playlist:PLmine");

    public static readonly string Settings = Fill("""
        {
          "format": 1,
          "route": "addon/snugshelf.youtube/settings/youtube",
          "title": "YouTube",
          "lang": "de",
          "kind": "page",
          "redirect": null,
          "appearance": {"backdrop": null},
          "sections": [
            {
              "id": "account",
              "title": "YouTube",
              "block": {
                "type": "stack",
                "v": 1,
                "props": {"axis": "vertical"},
                "children": [
                  {"type": "text", "v": 1, "props": {"text": "Verkn\u00fcpft mit My channel.", "style": "body"}},
                  {
                    "type": "button",
                    "v": 1,
                    "props": {"label": "Verkn\u00fcpfung l\u00f6sen", "style": "destructive"},
                    "action": {
                      "type": "call",
                      "operation": "unlinkYouTubeAccount",
                      "method": "DELETE",
                      "url": "/api/v1/youtube/account",
                      "then": {"type": "refresh", "sections": ["account"]},
                      "confirm": {
                        "title": "Verkn\u00fcpfung l\u00f6sen",
                        "message": "Snugshelf l\u00f6scht deine Glocken-Einstellungen, deinen Gesehen-Status und deine YouTube-Benachrichtigungen und widerruft den Zugriff bei Google.",
                        "confirmLabel": "Verkn\u00fcpfung l\u00f6sen",
                        "destructive": true
                      }
                    },
                    "a11y": {"label": "Verkn\u00fcpfung l\u00f6sen"}
                  },
                  {
                    "type": "button",
                    "v": 1,
                    "props": {"label": "Zugriffe im Google-Konto verwalten", "style": "plain"},
                    "action": {"type": "openUrl", "url": "https://myaccount.google.com/permissions"},
                    "a11y": {"label": "Zugriffe im Google-Konto verwalten"}
                  }
                ]
              },
              "a11y": {"heading": 2}
            }
          ],
          "toolbar": []
        }
        """, "");

    private static string Fill(string json, string from) => ViewFixture.Layout(json
        .Replace("<videos>", VideoCard.Replace("<from>", from, StringComparison.Ordinal), StringComparison.Ordinal));
}
