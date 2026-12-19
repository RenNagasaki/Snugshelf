namespace Snugshelf.Addons.Abstractions.Tests.Views;

/// <summary>The examples of VIEWS.md 8.4, verbatim.</summary>
internal static class ViewExamples
{
    public const string Home = """
        {
          "format": 1, "route": "home", "title": "Fuer dich", "lang": "de", "kind": "page", "redirect": null,
          "appearance": { "accent": "#c46a2b", "backdrop": null },
          "toolbar": [ { "type": "button", "v": 1, "props": { "icon": "search", "label": "Suche" }, "action": { "type": "navigate", "route": "search" } } ],
          "sections": [
            { "id": "featured", "title": null,
              "block": { "type": "hero", "v": 1, "props": { "mode": "random" },
                         "item": { "type": "itemCard", "v": 1, "props": { "style": "backdrop" }, "action": { "type": "navigate", "route": { "$bind": "view.route" } } } },
              "data": { "model": "ItemCard", "items": [ { "id": "0193a1", "view": { "route": "item/0193a1" }, "title": "Arrival", "year": 2016, "kind": "movie",
                        "poster": { "url": "/api/v1/images/0193f0?st=..." }, "userState": { "watched": false },
                        "labels": { "subtitle": "2016 - 1 Std. 56 Min.", "availability": "Verfuegbar" } } ],
                        "source": { "operation": "getHome", "url": "/api/v1/home?seed=48213", "next": null, "etag": "\"h1\"" } },
              "staleOn": ["item", "home-carousel"] },
            { "id": "continue-watching", "title": "Weiterschauen", "a11y": { "heading": 2 },
              "block": { "type": "hubRow", "v": 1, "props": { "style": "landscape" },
                         "item": { "type": "itemCard", "v": 1, "props": { "progress": { "$bind": "view.progress" } },
                                   "action": { "type": "engine", "engine": "video-player", "params": { "itemId": { "$bind": "id" }, "resume": true } } } },
              "data": { "model": "ItemCard", "items": [ { "id": "0193b2", "title": "Episode 4", "showTitle": "Severance", "view": { "route": "item/0193b2", "progress": 0.42 },
                        "labels": { "subtitle": "S2 E4 - noch 31 Min." } } ],
                        "source": { "operation": "getHome", "url": "/api/v1/home?seed=48213", "next": null, "etag": "\"h1\"" } },
              "staleOn": ["item-state", "progress"] }
          ]
        }
        """;

    public const string LibraryShelf = """
        {
          "format": 1, "route": "library/0193c3/shelf", "title": "Filme", "lang": "de", "kind": "tabs", "redirect": null,
          "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
          "sections": [
            { "id": "tabs", "block": { "type": "tabs", "v": 1, "props": { "selected": "shelf", "tabs": [
                { "key": "start", "label": "Start", "route": "library/0193c3/start" },
                { "key": "browse", "label": "Stoebern", "route": "library/0193c3/browse" },
                { "key": "shelf", "label": "Regal", "route": "library/0193c3/shelf" },
                { "key": "collections", "label": "Kollektionen", "route": "library/0193c3/collections" },
                { "key": "genres", "label": "Genres", "route": "library/0193c3/genres" } ] } } },
            { "id": "filters",
              "block": { "type": "filterBar", "v": 1, "props": { "sort": "title", "sortOptions": [ { "value": "title", "label": "Titel" }, { "value": "addedAt", "label": "Hinzugefuegt" } ],
                         "facetsUrl": "/api/v1/items/facets?libraryId=0193c3&kind=movie" } } },
            { "id": "grid",
              "block": { "type": "posterGrid", "v": 1, "props": { "letterIndex": true },
                         "item": { "type": "itemCard", "v": 1, "props": { "watched": { "$bind": "userState.watched" } }, "action": { "type": "navigate", "route": { "$bind": "view.route" } } } },
              "data": { "model": "ItemCard", "items": [ { "id": "0193a1", "view": { "route": "item/0193a1" }, "title": "Arrival", "labels": { "subtitle": "2016" } } ],
                        "source": { "operation": "listItems", "url": "/api/v1/items?libraryId=0193c3&kind=movie&sort=title", "next": "/api/v1/items?libraryId=0193c3&kind=movie&sort=title&cursor=eyJ0IjoiQiJ9", "etag": "\"g1\"" } },
              "staleOn": ["library-changed:0193c3", "item-state"] }
          ]
        }
        """;

    public const string MovieDetail = """
        {
          "format": 1, "route": "item/0193a1", "title": "Arrival", "lang": "de", "kind": "page", "redirect": null,
          "appearance": { "accent": "#c46a2b", "backdrop": { "url": "/api/v1/images/0193f1?st=..." } }, "toolbar": [],
          "sections": [
            { "id": "header", "block": { "type": "detailHeader", "v": 1, "props": {
                "title": { "$bind": "title" }, "meta": { "$bind": "labels.meta" }, "overview": { "$bind": "summary" }, "poster": { "$bind": "view.poster" } } },
              "data": { "model": "ItemView", "item": { "id": "0193a1", "title": "Arrival", "summary": "...", "view": { "poster": "/api/v1/images/0193f0?st=..." },
                        "labels": { "meta": "2016 - 1 Std. 56 Min. - FSK 12" } },
                        "source": { "operation": "getItem", "url": "/api/v1/items/0193a1", "next": null, "etag": "\"d1\"" } },
              "staleOn": ["item:0193a1"] },
            { "id": "actions", "block": { "type": "actionBar", "v": 1, "children": [
                { "type": "button", "v": 1, "props": { "label": "Abspielen", "icon": "play", "style": "primary" },
                  "action": { "type": "engine", "engine": "video-player", "params": { "itemId": "0193a1", "resume": false } } },
                { "type": "button", "v": 1, "props": { "label": "Gesehen", "icon": "check" },
                  "action": { "type": "toggle", "bind": "userState.watched",
                              "on": { "type": "call", "operation": "setItemState", "method": "PUT", "url": "/api/v1/items/0193a1/state", "body": { "watched": true } },
                              "off": { "type": "call", "operation": "setItemState", "method": "PUT", "url": "/api/v1/items/0193a1/state", "body": { "watched": false } } } },
                { "type": "button", "v": 1, "props": { "label": "Trailer", "icon": "play" },
                  "action": { "type": "engine", "engine": "trailer-embed", "params": { "videoKey": "tFMo3UJ4B4g", "site": "youtube" } } } ] },
              "staleOn": ["item-state:0193a1"] },
            { "id": "cast", "title": "Besetzung", "block": { "type": "castRow", "v": 1 },
              "data": { "model": "ItemCreditView", "items": [ { "personId": "0193p1", "name": "Amy Adams", "role": "Louise Banks", "view": { "route": "person/0193p1" } } ],
                        "source": { "operation": "getItem", "url": "/api/v1/items/0193a1", "next": null, "etag": "\"d1\"" } } }
          ]
        }
        """;

    public const string Requests = """
        {
          "format": 1, "route": "requests", "title": "Meine Anfragen", "lang": "de", "kind": "page", "redirect": null,
          "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
          "sections": [
            { "id": "mine", "block": { "type": "list", "v": 1, "item": { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
                { "type": "requestCard", "v": 1, "props": {
                    "title": { "$bind": "title" }, "status": { "$bind": "labels.status" }, "quality": { "$bind": "labels.quality" }, "poster": { "$bind": "view.poster" } },
                  "action": { "type": "navigate", "route": { "$bind": "view.route" } } },
                { "type": "button", "v": 1, "props": { "label": "Anfrage zurueckziehen", "style": "destructive" },
                  "action": { "type": "call", "operation": "cancelRequest", "method": "DELETE", "url": { "$bind": "view.actions.cancel.url" },
                              "then": { "type": "refresh", "sections": ["mine"] },
                              "confirm": { "title": "Anfrage zurueckziehen", "message": "Diese Anfrage zurueckziehen?", "confirmLabel": "Ja, zurueckziehen", "destructive": true } } } ] } },
              "data": { "model": "RequestView", "items": [
                  { "id": "0195d1", "kind": "movie", "catalogueId": "tmdb:693134", "title": "Dune: Part Two", "year": 2024, "is4K": true, "status": "sent",
                    "targetId": null, "targetName": null, "targetFallback": false, "qualityProfileId": null, "rootFolderPath": null, "tags": null,
                    "failureCode": null, "progress": null,
                    "view": { "route": "discover/movie/tmdb:693134" },
                    "labels": { "status": "Angefragt", "quality": "4K" } },
                  { "id": "0195d2", "kind": "movie", "catalogueId": "tmdb:945961", "title": "Alien: Romulus", "year": 2024, "is4K": false, "status": "pending",
                    "targetId": null, "targetName": null, "targetFallback": false, "qualityProfileId": null, "rootFolderPath": null, "tags": null,
                    "failureCode": null, "progress": null,
                    "view": { "route": "discover/movie/tmdb:945961", "actions": { "cancel": { "url": "/api/v1/requests/0195d2" } } },
                    "labels": { "status": "Angefragt", "quality": "Standard" } } ],
                  "source": { "operation": "listRequests", "url": "/api/v1/requests?page=1", "next": null, "etag": "\"r1\"" } },
              "staleOn": ["request-changed"] }
          ]
        }
        """;
}
