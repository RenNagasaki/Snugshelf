import { expect, test, type Page } from "@playwright/test";
import {
  admin,
  expectNoAxeViolations,
  removeLibrary,
  signInForToken,
  stubCatalogue,
} from "./helpers";

/**
 * Ausstiegskriterium M2 (WCAG 2.2 AA als Grundlage): axe über jede Seite der WebUI, auch die, die kein Ablauf-Spec
 * prüft (Über, Hinweise, Konto, Codes). Die Abläufe prüfen ihre Seiten im jeweiligen Zustand selbst (Dialoge, Raster,
 * Detailseiten). Läuft in den Projekten `<lauf>-items` (Admin aus admin.spec.ts, eine Anmeldung, Limit `auth`).
 */
test.describe.configure({ mode: "serial" });

const inItemsProject = () => test.info().project.name.endsWith("-items");

test.beforeEach(() => {
  test.skip(
    !inItemsProject(),
    "braucht den Admin aus admin.spec.ts (Projekt <lauf>-items)",
  );
});

async function expectPage(page: Page, path: string) {
  await page.goto(path);
  await expect(page.locator("main h2").first()).toBeVisible();
  await expectNoAxeViolations(page);
}

test("Seiten ohne Anmeldung", async ({ browser }) => {
  const context = await browser.newContext({ locale: "en-US" });
  try {
    const page = await context.newPage();
    for (const path of ["login", "code", "reset", "invite", "about"])
      await expectPage(page, path);
  } finally {
    await context.close();
  }
});

test("Seiten des Admins", async ({ browser }) => {
  test.setTimeout(150_000);
  const context = await browser.newContext({ locale: "en-US" });
  // No TMDB key on the E2E server: the Discover lists and pages come from stubs (D169 (5)).
  await stubCatalogue(context);
  try {
    const page = await context.newPage();
    const authorization = await signInForToken(
      page,
      admin.name,
      admin.password,
    );
    const users = (await (
      await page.request.get("api/v1/users", { headers: { authorization } })
    ).json()) as { id: string; name: string }[];
    const own = users.find((u) => u.name === admin.name);
    if (own === undefined) throw new Error("admin missing from GET /users");
    // discover/movie/tmdb:603: the details are not stubbed and no catalogue provider is active, so this checks the
    // error state with its page heading.
    // The person id exists nowhere: the 404 state of the person page with its heading.
    for (const path of [
      "",
      "account",
      "sections",
      "about",
      "search",
      "watchlist",
      "favorites",
      "discover",
      "discover/movie/tmdb:603",
      "person/00000000-0000-7000-8000-0000000000ff",
      "admin/libraries",
      "admin/jobs",
      "admin/content",
      "admin/users",
      `admin/users/${own.id}`,
      "admin/notices",
      "admin",
      "admin/import",
      "admin/appearance",
      "admin/settings",
      "admin/integrations",
    ]) {
      await expectPage(page, path);
    }
  } finally {
    await context.close();
  }
});

// Channel numbers reserved for plan `m6-web` (7000 to 7099), offset per project so no other spec collides.
const liveTvNumbers: Partial<Readonly<Record<string, number>>> = {
  "prefix-items": 7040,
  "lan-items": 7050,
};

test("Live TV pages", async ({ browser }) => {
  test.setTimeout(150_000);
  const project = test.info().project.name;
  const number = liveTvNumbers[project];
  if (number === undefined)
    throw new Error(`no channel number range for the project ${project}`);
  const context = await browser.newContext({ locale: "en-US" });
  try {
    const page = await context.newPage();
    const authorization = await signInForToken(
      page,
      admin.name,
      admin.password,
    );
    for (const path of [
      "livetv",
      "livetv/guide",
      "livetv/channels",
      "livetv/channels/new",
      "livetv/fillers",
      "livetv/clips",
    ]) {
      await expectPage(page, path);
    }
    const headers = { authorization };
    const options = await page.request.get("api/v1/livetv/options", {
      headers,
    });
    expect(options.status(), await options.text()).toBe(200);
    const profile = (
      (await options.json()) as { profiles: { key: string }[] }
    ).profiles.at(0);
    if (profile === undefined)
      throw new Error("GET /livetv/options lists no quality profile");
    // A plain channel without a schedule: createChannel of livetv.ts needs the livetv setup library.
    const created = await page.request.post("api/v1/channels", {
      headers,
      data: {
        name: `A11y channel ${project}`,
        number,
        visibility: "private",
        playback: "clientStitching",
        profileKey: profile.key,
        subtitleRule: "off",
      },
    });
    expect(created.status(), await created.text()).toBe(201);
    const id = ((await created.json()) as { id: string }).id;
    try {
      await expectPage(page, `livetv/channels/${id}`);
      await expectPage(page, `livetv/channels/${id}/schedule`);
    } finally {
      const removed = await page.request.delete(`api/v1/channels/${id}`, {
        headers,
      });
      expect(
        removed.ok(),
        `DELETE channel ${id}: ${String(removed.status())}`,
      ).toBe(true);
    }
  } finally {
    await context.close();
  }
});

test("Feedback I pages", async ({ browser }) => {
  test.setTimeout(150_000);
  const project = test.info().project.name;
  const context = await browser.newContext({ locale: "en-US" });
  // Stubbed catalogue lists, so the library's Browse tab exists (D169 (6)).
  await stubCatalogue(context);
  try {
    const page = await context.newPage();
    const authorization = await signInForToken(
      page,
      admin.name,
      admin.password,
    );
    const headers = { authorization };
    const movies = await page.request.get("api/v1/items?kind=movie", {
      headers,
    });
    expect(movies.ok(), await movies.text()).toBe(true);
    const movie = (
      (await movies.json()) as {
        items: { id: string; title: string; libraryId: string }[];
      }
    ).items.find((i) => i.title === "Big Buck Bunny");
    if (movie === undefined)
      throw new Error("Big Buck Bunny missing from GET /items");

    for (const path of [
      "account/plex",
      "account/youtube",
      `library/${movie.libraryId}`,
      `library/${movie.libraryId}/browse`,
      `library/${movie.libraryId}/shelf`,
      `library/${movie.libraryId}/collections`,
      `library/${movie.libraryId}/genres`,
    ]) {
      await expectPage(page, path);
    }
    await page.goto("account/plex");
    const signIn = page.getByRole("button", { name: "Sign in to Plex" });
    const selfImport = page.getByRole("link", { name: "Import from Plex" });
    await expect(signIn).toBeVisible();
    await expect(selfImport).toBeVisible();
    await expectNoAxeViolations(page);
    // The addon stays on, other specs use the same server: only this page gets the answer of a server without it.
    const selfImportTypes = "**/api/v1/self-import/types";
    await page.route(selfImportTypes, (route) => route.fulfill({ json: [] }));
    await page.reload();
    await expect(
      page.getByText("The import from Plex is not available right now."),
    ).toBeVisible();
    await expect(
      page.getByRole("navigation", { name: "Settings" }),
    ).toBeVisible();
    await expect(selfImport).toBeHidden();
    await expect(signIn).toBeHidden();
    await expectNoAxeViolations(page);
    await page.unroute(selfImportTypes);

    await page.goto(`library/${movie.libraryId}/browse`);
    await expect(
      page.getByRole("group", { name: "List" }).getByRole("button").first(),
    ).toHaveText("Trending");

    await page.goto(`item/${movie.id}`);
    await expect(page.getByRole("region", { name: "Reviews" })).toBeVisible();
    await expectNoAxeViolations(page);
    await page.getByRole("button", { name: "Recommend", exact: true }).click();
    const recommend = page.getByRole("dialog", {
      name: `Recommend ${movie.title}`,
    });
    await expect(recommend).toBeVisible();
    await expectNoAxeViolations(page);
    await page.keyboard.press("Escape");
    await expect(recommend).toBeHidden();

    await page.getByRole("button", { name: /^Notifications/ }).click();
    await expect(
      page.getByRole("dialog", { name: "Notifications" }),
    ).toBeVisible();
    await expectNoAxeViolations(page);
    await page.keyboard.press("Escape");

    const created = await page.request.post("api/v1/collections", {
      headers,
      data: {
        libraryId: movie.libraryId,
        name: `A11y collection ${project}`,
        kind: "manual",
        itemIds: [movie.id],
      },
    });
    expect(created.status(), await created.text()).toBe(201);
    const collectionId = ((await created.json()) as { id: string }).id;
    try {
      await expectPage(page, `collections/${collectionId}`);
    } finally {
      const removed = await page.request.delete(
        `api/v1/collections/${collectionId}`,
        { headers },
      );
      expect(removed.status(), `DELETE collection ${collectionId}`).toBe(204);
    }

    // Only the link prompt: a linked account needs Google, which only the stubs of youtube.spec.ts provide.
    const youtube = await page.request.post("api/v1/libraries", {
      headers,
      data: { name: `A11y YouTube ${project}`, type: "youtube", folders: [] },
    });
    expect(youtube.status(), await youtube.text()).toBe(201);
    const youtubeId = ((await youtube.json()) as { id: string }).id;
    try {
      await expectPage(page, `youtube/${youtubeId}`);
    } finally {
      await removeLibrary(page.request, authorization, youtubeId);
    }
  } finally {
    await context.close();
  }
});
