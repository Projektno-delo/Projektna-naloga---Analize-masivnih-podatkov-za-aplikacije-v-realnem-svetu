const axios = require('axios');
const cheerio = require('cheerio');
const fs = require('fs');
const { getCollection, connect } = require('./db');
const { upsertTrails } = require('./services/trailService');

const BASE_URL = 'https://www.hribi.net';
const HEADERS = { 'User-Agent': 'Mozilla/5.0' };

// Vsa slovenska gorovja na hribi.net. Pri porazdeljenem zajemu (porazdeljeno-procesiranje/trails_mpi)
// se regije razdelijo med vozlisca: master prebere seznam gora vsake regije, delavci pa gore obdelajo.
const REGIONS = [
  { name: 'Julijske Alpe', url: '/gorovje/julijske_alpe/1' },
  { name: 'Karavanke', url: '/gorovje/karavanke/11' },
  { name: 'Kamniško-Savinjske Alpe', url: '/gorovje/kamnisko_savinjske_alpe/3' },
  { name: 'Pohorje', url: '/gorovje/pohorje_dravinjske_gorice_in_haloze/4' },
  { name: 'Polhograjsko hribovje in Ljubljana', url: '/gorovje/polhograjsko_hribovje_in_ljubljana/5' },
  { name: 'Škofjeloško, Cerkljansko hribovje in Jelovica', url: '/gorovje/skofjelosko_cerkljansko_hribovje_in_jelovica/21' },
  { name: 'Posavsko hribovje in Dolenjska', url: '/gorovje/posavsko_hribovje_in_dolenjska/25' },
  { name: 'Goriško, Notranjsko in Snežniško hribovje', url: '/gorovje/gorisko_notranjsko_in_sneznisko_hribovje/26' },
  { name: 'Strojna, Košenjak, Kozjak in Slovenske gorice', url: '/gorovje/strojna_kosenjak_kozjak_in_slovenske_gorice/162' },
  { name: 'Prekmurje', url: '/gorovje/prekmurje/163' },
];

const TRAIL_DELAY_MS = 300;
const MOUNTAIN_DELAY_MS = 500;

const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

async function loadPage(url) {
  const response = await axios.get(url, { headers: HEADERS, timeout: 10000 });
  return cheerio.load(response.data);
}

// Povezave do gora v regiji (npr. /gora/triglav/1/1).
async function getMountainLinks(region) {
  const $ = await loadPage(`${BASE_URL}${region.url}`);
  const mountainLinks = [];
  $('a[href^="/gora/"]').each((idx, el) => {
    const href = $(el).attr('href');
    if (href && !mountainLinks.includes(href)) {
      mountainLinks.push(href);
    }
  });
  return mountainLinks;
}

async function scrapeTrailDetails(trailUrl) {
  let elevation = '';
  let distance = '';

  try {
    const $t = await loadPage(trailUrl);
    const detailsText = $t('.naslov_desno').text() || $t('body').text();

    const elevMatch = detailsText.match(/Višinska razlika:\s*([\d\s]+)m/i) || detailsText.match(/(\d{3,4})\s*m/);
    if (elevMatch) elevation = elevMatch[1].trim();

    const distMatch = detailsText.match(/Dolžina:\s*([\d,.]+)\s*km/i) || detailsText.match(/(\d+(?:[.,]\d+)?)\s*km/);
    if (distMatch) distance = distMatch[1].trim();

    if (!elevation) {
      $t('table.izlet_podatki tr').each((i, row) => {
        const label = $t(row).find('td').first().text();
        if (label.includes('Višina cilja')) {
          elevation = $t(row).find('td').last().text().trim();
        }
      });
    }
  } catch (e) {
    console.error(`Error fetching trail details: ${e.message}`);
  }

  return { elevation, distance };
}

// Vse poti ene gore. Ce strani gore ni mogoce prebrati, vrze napako (klicatelj se odloci, kaj naredi).
async function scrapeMountain(mountainHref, regionName, { maxTrails = Infinity, verbose = true } = {}) {
  const $m = await loadPage(`${BASE_URL}${mountainHref}`);
  const mountain = $m('h1').first().text().trim();
  const trails = [];

  // Stolpce preglednice poti poiscemo po naslovu (Poti | Čas | Dolžina poti | Zahtevnost),
  // ker hribi.net vrstni red stolpcev spreminja.
  const headers = $m('table.TPoti tr.naslov1 td').toArray().map(td => $m(td).text().trim().toLowerCase());
  const column = (label, fallback) => {
    const index = headers.findIndex(header => header.startsWith(label));
    return (index >= 0 ? index : fallback) + 1;
  };
  const durationColumn = column('čas', 1);
  const distanceColumn = column('dolžina', 2);
  const difficultyColumn = column('zahtevnost', 3);

  for (const tr of $m('table tr').toArray()) {
    if (trails.length >= maxTrails) break;

    const trailLink = $m(tr).find('a[href^="/izlet/"]').first();
    if (trailLink.length === 0) continue;

    let name = trailLink.text().trim();
    const relativeUrl = trailLink.attr('href');
    const duration = $m(tr).find(`td:nth-child(${durationColumn})`).text().trim();
    const difficulty = $m(tr).find(`td:nth-child(${difficultyColumn})`).text().trim();
    const tableDistance = $m(tr).find(`td:nth-child(${distanceColumn})`).text().match(/([\d,.]+)\s*km/i)?.[1];

    if (duration && name.includes(duration)) {
      name = name.split(duration)[0].trim();
    }
    if (!name || !relativeUrl) continue;

    const trailUrl = `${BASE_URL}${relativeUrl}`;
    if (verbose) console.log(`    Fetching details for: ${name}`);
    const { elevation, distance } = await scrapeTrailDetails(trailUrl);

    trails.push({
      name,
      url: trailUrl,
      region: regionName,
      mountain,
      duration: duration || 'N/A',
      difficulty: difficulty.toLowerCase() || 'srednje',
      elevation,
      distance: tableDistance || distance,
      scrapedAt: new Date(),
    });
    await sleep(TRAIL_DELAY_MS);
  }

  return trails;
}

// Zaporedni zajem (brez gruce). Uporablja se ob prvem zagonu backenda in kot osnova za meritve pohitritve.
async function scrapeAllSequential({ mountainsPerRegion = 8, trailsPerMountain = Infinity, trailsPerRegion = Infinity, verbose = true } = {}) {
  const allTrails = [];

  for (const region of REGIONS) {
    if (verbose) console.log(`\n--- Region: ${region.name} ---`);
    let regionTrails = 0;
    try {
      const mountainLinks = await getMountainLinks(region);
      if (verbose) console.log(`Found ${mountainLinks.length} mountains in ${region.name}.`);

      for (const mountainHref of mountainLinks.slice(0, mountainsPerRegion)) {
        if (regionTrails >= trailsPerRegion) break;
        try {
          if (verbose) console.log(`  Scraping mountain: ${mountainHref}`);
          const maxTrails = Math.min(trailsPerMountain, trailsPerRegion - regionTrails);
          const trails = await scrapeMountain(mountainHref, region.name, { maxTrails, verbose });
          allTrails.push(...trails);
          regionTrails += trails.length;
          await sleep(MOUNTAIN_DELAY_MS);
        } catch (err) {
          console.error(`  Error scraping mountain ${mountainHref}:`, err.message);
        }
      }
    } catch (error) {
      console.error(`Error scraping region ${region.name}:`, error.message);
    }
  }

  return allTrails;
}

async function scrapeAndSaveTrails({ force = false, mountainsPerRegion = 8, trailsPerRegion = 10 } = {}) {
  try {
    await connect();
    const trailsCollection = await getCollection('trails');

    const count = await trailsCollection.countDocuments();
    if (count > 0 && !force) {
      console.log(`Database already contains ${count} trails. Skipping initial scrape.`);
      return [];
    }

    const allTrails = await scrapeAllSequential({ mountainsPerRegion, trailsPerRegion });

    if (allTrails.length > 0) {
      console.log(`\nSaving ${allTrails.length} trails to database`);
      await upsertTrails(allTrails);
    }

    return allTrails;
  } catch (error) {
    console.error('Fatal error in scrapeAndSaveTrails:', error);
    throw error;
  }
}

// ---- Ukazi za porazdeljeni zajem (klice jih porazdeljeno-procesiranje/trails_mpi) ----

// Seznam nalog: vrstica "regija<TAB>povezava do gore" za vsako goro.
async function cliRegions(outFile, mountainsPerRegion) {
  const pages = await Promise.all(REGIONS.map(async region => {
    try {
      return { region, links: await getMountainLinks(region) };
    } catch (error) {
      console.error(`Regije ${region.name} ni mogoce prebrati: ${error.message}`);
      return { region, links: [] };
    }
  }));
  const lines = [];
  for (const { region, links } of pages) {
    for (const href of links.slice(0, mountainsPerRegion)) {
      lines.push(`${region.name}\t${href}\n`);
    }
  }
  fs.writeFileSync(outFile, lines.join(''));
  if (lines.length === 0) {
    console.error('Nobene regije s hribi.net ni bilo mogoce prebrati.');
    process.exit(2);
  }
}

// Poti ene gore v datoteko JSONL (ena pot na vrstico). Koda 2: hribi.net ni dosegljiv.
async function cliMountain(region, href, outFile, trailsPerMountain) {
  let trails;
  try {
    trails = await scrapeMountain(href, region, { maxTrails: trailsPerMountain, verbose: false });
  } catch (error) {
    console.error(`Gore ${href} ni mogoce prebrati: ${error.message}`);
    process.exit(2);
  }
  fs.writeFileSync(outFile, trails.map(trail => JSON.stringify(trail) + '\n').join(''));
  await sleep(MOUNTAIN_DELAY_MS);
}

// Shrani zbrane poti (JSONL) v MongoDB in zapise povzetek zajema.
async function cliSave(inFile, metaFile) {
  const trails = fs.readFileSync(inFile, 'utf8')
    .split('\n')
    .filter(Boolean)
    .map(line => {
      const trail = JSON.parse(line);
      trail.scrapedAt = new Date(trail.scrapedAt);
      return trail;
    });
  await connect();
  const saved = await upsertTrails(trails);
  const meta = metaFile && fs.existsSync(metaFile) ? JSON.parse(fs.readFileSync(metaFile, 'utf8')) : {};
  const byRegion = {};
  for (const trail of saved) byRegion[trail.region] = (byRegion[trail.region] || 0) + 1;
  const runs = await getCollection('trailScrapeRuns');
  await runs.insertOne({
    ...meta,
    trails: saved.length,
    byRegion: Object.entries(byRegion).map(([region, count]) => ({ region, count })),
    createdAt: new Date(),
  });
  console.log(`[STATUS] V bazo shranjenih poti: ${saved.length}`);
}

module.exports = {
  REGIONS,
  getMountainLinks,
  scrapeMountain,
  scrapeAllSequential,
  scrapeAndSaveTrails,
};

if (require.main === module) {
  const [command, ...args] = process.argv.slice(2);
  const number = (value, fallback) => (value && Number(value) > 0 ? Number(value) : fallback);
  let task;

  if (command === 'regions') {
    task = cliRegions(args[0], number(args[1], Infinity));
  } else if (command === 'mountain') {
    task = cliMountain(args[0], args[1], args[2], number(args[3], Infinity));
  } else if (command === 'save') {
    task = cliSave(args[0], args[1]);
  } else if (command === 'sequential') {
    // Osnova za meritve: enak obseg kot na gruci, zaporedno in brez shranjevanja.
    const start = Date.now();
    task = scrapeAllSequential({
      mountainsPerRegion: number(args[0], Infinity),
      trailsPerMountain: number(args[1], Infinity),
      verbose: false,
    }).then(trails => {
      console.log(`Zaporedno: ${trails.length} poti, ${((Date.now() - start) / 1000).toFixed(1)} s`);
    });
  } else {
    task = scrapeAndSaveTrails({ force: command === '--force' });
  }

  task.then(() => process.exit(0)).catch(error => {
    console.error(error.message || error);
    process.exit(1);
  });
}
