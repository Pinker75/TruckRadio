// Test oracle: execute only the pinned refresh/sortObject functions with inert UI/network stubs.
// Not part of the production importer or runtime. No application, server or radio is started.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const vm = require('node:vm');
const root = path.resolve(__dirname, '../..');
const original = fs.readFileSync(path.join(root, 'source/ets2-local-radio/web/lib/js/main.js'));
const hash = crypto.createHash('sha256').update(original).digest('hex');
const expectedHash = 'c1745895f673bf5c1f8ebd6ca6b97a52a19bfc6491ecaddbbf9d85b5813765d2';
if (hash !== expectedHash) throw new Error('Pinned main.js hash changed');
const source = original.toString('utf8');
const refresh = source.slice(source.indexOf('function refresh(data) {'), source.indexOf('function setRadioStation('));
const sortObject = source.slice(source.indexOf('function sortObject(obj) {'), source.indexOf('function getBrowser('));
const marker = 'available_countries = sortObject(available_countries);';
if (refresh.split(marker).length !== 2) throw new Error('Capture point changed');
const instrumented = refresh.replace(marker, '__capture(available_countries, country_best_reception, city_lowest_distance);' + marker);
const visibility = source.split('\n').find(l => l.includes('if (typeof stations[key][j]["relative_radius"]'))?.trim();
if (!visibility?.endsWith(' {')) throw new Error('Station visibility expression changed');
const condition = visibility.slice(4, -3);
const fixture = JSON.parse(fs.readFileSync(path.join(__dirname, 'cases.json'), 'utf8'));
const outputs = [];
for (const c of fixture.cases) {
  let capture = null, selected = null;
  const countries = { global: { relative_radius: 1 } };
  for (const r of c.regions) countries[r.id] = { relative_radius: r.relativeRadius };
  const properties = {};
  for (const city of c.cities) properties[city.gameName] = { relative_radius: city.relativeRadius, relative_whitenoise: city.relativeWhitenoise };
  const stations = {};
  for (const station of c.stations) {
    if (!stations[station.regionId]) stations[station.regionId] = [];
    const row = { name: station.name, url: station.id };
    if (station.relativeRadius !== null) row.relative_radius = station.relativeRadius;
    stations[station.regionId].push(row);
  }
  const dollar = () => ({ html() {} });
  dollar.getJSON = (url, callback) => {
    const region = url.split('/').at(-1);
    const id = c.favorites[region];
    callback({ Name: id ? (c.stations.find(s => s.id === id)?.name ?? 'Missing favorite') : '' });
  };
  const context = vm.createContext({
    cities: c.cities.map(city => ({ gameName: city.gameName, country: city.regionId, x: city.x, z: city.z })),
    city_properties: properties, country_properties: countries, stations,
    g_skinConfig: { radius: c.baseRadius, threshold: { ets2: c.threshold } },
    g_game: 'ets2', g_show_all: false, g_initial_received: false, g_countries: {},
    g_current_country: c.currentRegion, g_last_nearest_country: c.lastRecommendedRegion,
    g_api: 'inert', controlRemote: false, $: dollar,
    document: { getElementById: () => ({ paused: false }) },
    setRadioStation: (url, country) => { selected = { stationId: url, regionId: country }; context.g_current_country = country; },
    refreshStations() {}, setWhitenoise() {},
    __capture: (regions, best, nearest) => { capture = { regions: JSON.parse(JSON.stringify(regions)), bestRegionId: best, nearestGameName: nearest }; },
    data: { TruckValues: { Positioning: { HeadPositionInWorldSpace: { X: c.position.x, Y: c.position.y, Z: c.position.z } } } }
  }, { codeGeneration: { strings: false, wasm: false } });
  let error = null;
  try { vm.runInContext(sortObject + instrumented + '\nrefresh(data);', context, { timeout: 1000 }); }
  catch (e) { error = e.name + ': ' + e.message; }
  const visible = [];
  if (capture) for (const key of Object.keys(capture.regions)) {
    for (let j = 0; j < (stations[key]?.length ?? 0); j++) {
      context.key = key; context.j = j; context.g_countries = capture.regions;
      if (vm.runInContext('(' + condition + ')', context, { timeout: 1000 })) visible.push(stations[key][j].url);
    }
  }
  outputs.push({ id: c.id, capture, selected, visibleStationIds: visible.sort(), error,
    expectedDifference: c.expectedDifference });
}
const evidence = { mainJsSha256: hash, upstreamCommit: '58596d4dcc2eca65694ece5cd22300f18f3d8cda',
  method: 'Exact pinned refresh and sortObject, one inert capture call; exact original station-visibility expression; no network', outputs };
const receptionSource = source.slice(source.indexOf('function setWhitenoise(volume) {'), source.indexOf('function setFavouriteStation('));
const receptionOutputs = fixture.receptionCases.map(c => {
  const player = { volume: c.previousPlayerVolume }, noise = { volume: 0 };
  let fadeMilliseconds = 0;
  const dollar = () => ({ stop() {}, html() {}, animate(values, ms) { player.volume = values.volume; fadeMilliseconds = ms; } });
  const seededMath = Object.create(Math); seededMath.random = () => c.randomSample;
  const context = vm.createContext({ Math: seededMath, g_whitenoise: c.noiseEnabled, g_volume: c.volume,
    document: { getElementById: id => id === 'player' ? player : noise }, $: dollar });
  vm.runInContext(receptionSource + `\nsetWhitenoise(${c.q});`, context, { timeout: 1000 });
  return { id: c.id, noiseVolume: noise.volume, playerVolume: player.volume, playerFadeMilliseconds: fadeMilliseconds };
});
evidence.receptionOutputs = receptionOutputs;
const out = path.resolve(root, process.env.TRUCKRADIO_GEOGRAPHY_LAB || 'lab/stage2d');
const relative = path.relative(path.join(root, 'lab'), out);
if (!relative || relative.startsWith('..') || path.isAbsolute(relative)) throw new Error('Evidence must stay inside workspace lab');
fs.mkdirSync(out, { recursive: true });
fs.writeFileSync(path.join(out, 'upstream-oracle.json'), JSON.stringify(evidence, null, 2) + '\n');
console.log(JSON.stringify({ cases: outputs.length, sourceErrors: outputs.filter(o => o.error).map(o => ({id:o.id,error:o.error})) }));
