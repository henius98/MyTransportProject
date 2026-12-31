import { readFile } from "node:fs/promises";
import { before, after, beforeEach, test } from "node:test";
import {
  initializeTestEnvironment,
  assertSucceeds,
  assertFails,
} from "@firebase/rules-unit-testing";
import { doc, getDoc, setDoc, deleteDoc } from "firebase/firestore";

let environment;
const settings = (db) => doc(db, "users/alice/data/settings");

before(async () => {
  environment = await initializeTestEnvironment({
    projectId: "demo-mytransport",
    firestore: {
      rules: await readFile(
        new URL("../../firestore/firestore.rules", import.meta.url),
        "utf8",
      ),
    },
  });
});
beforeEach(async () => environment.clearFirestore());
after(async () => environment?.cleanup());

test("owner can create, read, merge, and delete preferences", async () => {
  const ref = settings(environment.authenticatedContext("alice").firestore());
  await assertSucceeds(
    setDoc(ref, {
      theme: "light",
      language: "ms-MY",
      hasSeenWelcome: true,
      defaultLocation: { latitude: 3.139, longitude: 101.6869 },
    }),
  );
  await assertSucceeds(getDoc(ref));
  await assertSucceeds(setDoc(ref, { theme: "dark" }, { merge: true }));
  await assertSucceeds(deleteDoc(ref));
});

test("anonymous users and other accounts cannot access preferences", async () => {
  for (const context of [
    environment.unauthenticatedContext(),
    environment.authenticatedContext("bob"),
  ]) {
    const ref = settings(context.firestore());
    await assertFails(getDoc(ref));
    await assertFails(setDoc(ref, { theme: "light" }));
    await assertFails(deleteDoc(ref));
  }
});

test("owners cannot grant themselves roles or write outside preferences", async () => {
  const db = environment.authenticatedContext("alice").firestore();
  await assertFails(setDoc(settings(db), { theme: "dark", role: "admin" }));
  await assertFails(setDoc(doc(db, "users/alice"), { role: "admin" }));
  await assertFails(
    setDoc(doc(db, "users/alice/data/private"), { value: "anything" }),
  );
});

test("invalid preference types and coordinates are rejected", async () => {
  const ref = settings(environment.authenticatedContext("alice").firestore());
  for (const invalid of [
    { theme: "rainbow" },
    { language: "unknown" },
    { hasSeenWelcome: "yes" },
    { defaultLocation: { latitude: 91, longitude: 0 } },
    { defaultLocation: { latitude: 0, longitude: 181 } },
    { defaultLocation: { latitude: "3", longitude: 100 } },
    { defaultLocation: { latitude: 3 } },
    { defaultLocation: { latitude: 3, longitude: 100, extra: true } },
  ])
    await assertFails(setDoc(ref, invalid));
});

test("optional preference fields can be omitted or null", async () => {
  const ref = settings(environment.authenticatedContext("alice").firestore());
  await assertSucceeds(setDoc(ref, { language: "en-US" }));
  await assertSucceeds(
    setDoc(ref, {
      theme: null,
      language: null,
      hasSeenWelcome: null,
      defaultLocation: null,
      favoriteRoutes: null,
      favoritePlaces: null,
      weatherComfort: null,
    }),
  );
});

test("favoriteRoutes enforces schema and max 10 routes", async () => {
  const ref = settings(environment.authenticatedContext("alice").firestore());
  const validRoute = (i) => ({
    id: `fav-${i}`,
    origin: "KL Sentral",
    destination: "KLCC",
    travelMode: "TRANSIT",
    lineSummary: "KJ",
    boardingStop: "KL Sentral",
  });

  await assertSucceeds(
    setDoc(ref, {
      theme: "dark",
      language: "ms-MY",
      hasSeenWelcome: true,
      defaultLocation: { latitude: 3.139, longitude: 101.6869 },
      favoriteRoutes: Array.from({ length: 10 }, (_, i) => validRoute(i)),
    }, { merge: true }),
  );
  await assertSucceeds(
    setDoc(ref, {
      favoriteRoutes: [
        {
          id: "fav-min",
          origin: "Origin",
          destination: "Destination",
          travelMode: "TRANSIT",
          lineSummary: null,
          boardingStop: null,
        },
      ],
    }, { merge: true }),
  );
  await assertSucceeds(setDoc(ref, { favoriteRoutes: [] }, { merge: true }));

  for (const invalid of [
    { favoriteRoutes: "not-a-list" },
    { favoriteRoutes: Array.from({ length: 11 }, (_, i) => validRoute(i)) },
    { favoriteRoutes: [{ ...validRoute(0), id: "" }] },
    { favoriteRoutes: [{ ...validRoute(0), id: "a".repeat(129) }] },
    { favoriteRoutes: [{ ...validRoute(0), origin: "" }] },
    { favoriteRoutes: [{ ...validRoute(0), destination: "" }] },
    { favoriteRoutes: [{ ...validRoute(0), travelMode: "FLYING" }] },
    { favoriteRoutes: [{ ...validRoute(0), travelMode: "TRANSIT_EXTRA" }] },
    { favoriteRoutes: [{ ...validRoute(0), extra: true }] },
    { favoriteRoutes: [{ id: "fav-missing-dest", origin: "A", travelMode: "TRANSIT" }] },
    { favoriteRoutes: [{ ...validRoute(0), lineSummary: 123 }] },
    { favoriteRoutes: [{ ...validRoute(0), lineSummary: "a".repeat(201) }] },
  ]) {
    await assertFails(setDoc(ref, invalid, { merge: true }));
  }
});

test("favoritePlaces enforces schema, coordinates, and max 10 places", async () => {
  const ref = settings(environment.authenticatedContext("alice").firestore());
  const validPlace = (i) => ({
    id: i === 0 ? "home" : i === 1 ? "work" : `place-${i}`,
    kind: i === 0 ? "home" : i === 1 ? "work" : "custom",
    label: i === 0 ? "Home" : i === 1 ? "Work" : `Place ${i}`,
    address: "KL Sentral, Kuala Lumpur",
    latitude: 3.134,
    longitude: 101.686,
  });

  await assertSucceeds(
    setDoc(ref, {
      favoritePlaces: Array.from({ length: 10 }, (_, i) => validPlace(i)),
    }, { merge: true }),
  );
  await assertSucceeds(
    setDoc(ref, {
      favoritePlaces: [
        {
          id: "home",
          kind: "home",
          label: "Home",
          address: "123 Jalan Ampang",
          latitude: 3.157,
          longitude: 101.712,
        },
      ],
    }, { merge: true }),
  );
  await assertSucceeds(setDoc(ref, { favoritePlaces: [] }, { merge: true }));

  for (const invalid of [
    { favoritePlaces: "not-a-list" },
    { favoritePlaces: Array.from({ length: 11 }, (_, i) => validPlace(i)) },
    { favoritePlaces: [{ ...validPlace(0), id: "" }] },
    { favoritePlaces: [{ ...validPlace(0), id: "a".repeat(129) }] },
    { favoritePlaces: [{ ...validPlace(0), kind: "gym" }] },
    { favoritePlaces: [{ ...validPlace(0), label: "" }] },
    { favoritePlaces: [{ ...validPlace(0), label: "a".repeat(61) }] },
    { favoritePlaces: [{ ...validPlace(0), address: "" }] },
    { favoritePlaces: [{ ...validPlace(0), address: "a".repeat(301) }] },
    { favoritePlaces: [{ ...validPlace(0), latitude: 91 }] },
    { favoritePlaces: [{ ...validPlace(0), longitude: -181 }] },
    { favoritePlaces: [{ ...validPlace(0), latitude: "3.13" }] },
    { favoritePlaces: [{ ...validPlace(0), extra: true }] },
    { favoritePlaces: [{ id: "home", kind: "home", label: "Home", address: "KL" }] },
  ]) {
    await assertFails(setDoc(ref, invalid, { merge: true }));
  }
});

test("weatherComfort enforces schema and bounds", async () => {
  const ref = settings(environment.authenticatedContext("alice").firestore());

  await assertSucceeds(
    setDoc(ref, { weatherComfort: { temperatureC: 30, rainChancePercent: 30 } }, { merge: true }),
  );
  await assertSucceeds(
    setDoc(ref, { weatherComfort: { temperatureC: 27.5, rainChancePercent: 0 } }, { merge: true }),
  );
  await assertSucceeds(
    setDoc(ref, { weatherComfort: { temperatureC: -20, rainChancePercent: 100 } }, { merge: true }),
  );
  await assertSucceeds(
    setDoc(ref, { weatherComfort: { temperatureC: 55, rainChancePercent: 45 } }, { merge: true }),
  );

  for (const invalid of [
    { weatherComfort: "hot" },
    { weatherComfort: { temperatureC: -20.1, rainChancePercent: 30 } },
    { weatherComfort: { temperatureC: 55.1, rainChancePercent: 30 } },
    { weatherComfort: { temperatureC: "30", rainChancePercent: 30 } },
    { weatherComfort: { temperatureC: 30, rainChancePercent: -1 } },
    { weatherComfort: { temperatureC: 30, rainChancePercent: 101 } },
    { weatherComfort: { temperatureC: 30, rainChancePercent: 30.5 } },
    { weatherComfort: { temperatureC: 30, rainChancePercent: "30" } },
    { weatherComfort: { temperatureC: 30 } },
    { weatherComfort: { rainChancePercent: 30 } },
    { weatherComfort: { temperatureC: 30, rainChancePercent: 30, extra: true } },
  ]) {
    await assertFails(setDoc(ref, invalid));
  }
});

test("taskExtensions enforces max 20 task dependency references", async () => {
  const db = environment.authenticatedContext("alice").firestore();
  const extRef = doc(db, "users/alice/taskExtensions/list1__task1");
  await assertSucceeds(
    setDoc(extRef, {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 30,
      dependsOn: [
        { taskListId: "list1", taskId: "dep-1" },
        { taskListId: "list1", taskId: "dep-2" },
      ],
      startedAt: null,
    }),
  );
  await assertFails(
    setDoc(extRef, {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 30,
      dependsOn: Array.from({ length: 21 }, (_, i) => ({ taskListId: "list1", taskId: `dep-${i}` })),
      startedAt: null,
    }),
  );
  await assertFails(
    setDoc(extRef, {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 30,
      dependsOn: ["string-dep-not-allowed"],
      startedAt: null,
    }),
  );
  await assertFails(
    setDoc(extRef, {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 30,
      dependsOn: [{ nested: "invalid" }],
      startedAt: null,
    }),
  );
  await assertFails(
    setDoc(extRef, {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 30,
      dependsOn: [{ taskListId: "", taskId: "dep-1" }],
      startedAt: null,
    }),
  );
  await assertFails(
    setDoc(extRef, {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 30,
      dependsOn: [{ taskListId: "list1", taskId: "" }],
      startedAt: null,
    }),
  );
  await assertFails(
    setDoc(extRef, {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 30,
      dependsOn: [{ taskListId: "list1", taskId: "dep-1", extra: "not-allowed" }],
      startedAt: null,
    }),
  );
  await assertFails(
    setDoc(extRef, {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 30,
      dependsOn: [
        { taskListId: "list1", taskId: "dep-0" },
        { taskListId: "", taskId: "invalid-middle" },
        { taskListId: "list1", taskId: "dep-2" },
      ],
      startedAt: null,
    }),
  );
});

test("backend-only googleConnections and pushDevices collections deny all client access", async () => {
  const aliceDb = environment.authenticatedContext("alice").firestore();
  const anonDb = environment.unauthenticatedContext().firestore();

  await assertFails(getDoc(doc(aliceDb, "users/alice/googleConnections/calendar")));
  await assertFails(setDoc(doc(aliceDb, "users/alice/googleConnections/calendar"), { refreshToken: "x" }));
  await assertFails(getDoc(doc(aliceDb, "pushDevices/device-1")));
  await assertFails(setDoc(doc(aliceDb, "pushDevices/device-1"), { uid: "alice", token: "tok" }));
  await assertFails(getDoc(doc(anonDb, "pushDevices/device-1")));
});

test("taskExtensions enforces strict owner isolation against other users and guests", async () => {
  const aliceDb = environment.authenticatedContext("alice").firestore();
  const bobDb = environment.authenticatedContext("bob").firestore();
  const anonDb = environment.unauthenticatedContext().firestore();

  const alicePath = "users/alice/taskExtensions/ext-iso";
  await assertSucceeds(
    setDoc(doc(aliceDb, alicePath), {
      taskListId: "list1",
      taskId: "task1",
      estimatedMinutes: 15,
      dependsOn: [],
      startedAt: null,
    }),
  );

  await assertFails(getDoc(doc(bobDb, alicePath)));
  await assertFails(setDoc(doc(bobDb, alicePath), { taskListId: "list1", taskId: "task1" }));
  await assertFails(deleteDoc(doc(bobDb, alicePath)));
  await assertFails(getDoc(doc(anonDb, alicePath)));
  await assertFails(deleteDoc(doc(anonDb, alicePath)));
});

test("apiKeys enforces provider schema, max 5 entries, and rejects control characters", async () => {
  const ref = settings(environment.authenticatedContext("alice").firestore());
  const validEntry = (i) => ({
    id: `k-${i}`,
    label: `Key ${i}`,
    key: `secret-value-${i}`,
    enabled: true,
    authFailed: false,
    cooldownUntil: null,
  });

  await assertSucceeds(
    setDoc(
      ref,
      {
        apiKeys: {
          googleMaps: {
            activeKeyId: "k-0",
            entries: Array.from({ length: 5 }, (_, i) => validEntry(i)),
          },
          openWeatherMap: { activeKeyId: "default", entries: [] },
          metMalaysia: null,
          singaporeNea: {
            activeKeyId: "nea-1",
            entries: [
              {
                id: "nea-1",
                label: null,
                key: "nea-valid-key",
                enabled: true,
                authFailed: false,
                cooldownUntil: 1767000000,
              },
            ],
          },
        },
      },
      { merge: true },
    ),
  );

  // Unknown provider rejected.
  await assertFails(setDoc(ref, { apiKeys: { unknownProvider: { entries: [] } } }));

  // More than 5 entries rejected.
  await assertFails(
    setDoc(ref, {
      apiKeys: {
        googleMaps: {
          activeKeyId: "k-0",
          entries: Array.from({ length: 6 }, (_, i) => validEntry(i)),
        },
      },
    }),
  );

  // Newline in key rejected.
  await assertFails(
    setDoc(ref, {
      apiKeys: {
        openWeatherMap: {
          activeKeyId: "bad",
          entries: [{ id: "bad", key: "abc\ndef", enabled: true }],
        },
      },
    }),
  );
});
