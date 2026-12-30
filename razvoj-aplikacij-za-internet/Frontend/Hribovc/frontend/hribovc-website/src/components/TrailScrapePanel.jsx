import { useProcessingJob } from '../utils/useProcessingJob'
import { useClusterReport } from '../utils/useClusterReport'
import ProcessingOutput from './ProcessingOutput'
import './Processing.css'

function TrailScrapePanel() {
  const { job, running, start } = useProcessingJob()
  const report = useClusterReport('trails', job)

  return (
    <section className="processing-panel">
      <div className="processing-block">
        <h2>Porazdeljeno zajemanje poti</h2>
        <p className="processing-step">
          Regije hribi.net se razdelijo med vozlišča gruče, vsako vozlišče zajame svoje gore in poti.
        </p>
        <button type="button" className="auth-btn" disabled={running} onClick={() => start('/processing/trails')}>
          {running ? 'Zajem teče...' : 'Zaženi zajem poti'}
        </button>
        {report && (
          <dl className="processing-summary">
            <dt>Zadnji zajem</dt>
            <dd>{new Date(report.createdAt).toLocaleString('sl-SI')}</dd>
            <dt>Regije / gore / poti</dt>
            <dd>{report.regions} / {report.mountains} / {report.trails}</dd>
            <dt>Procesi</dt>
            <dd>{report.processes}</dd>
            <dt>Čas zajema</dt>
            <dd>{Number(report.scrapeSeconds).toFixed(1)} s</dd>
            {(report.byRegion || []).map(entry => (
              <div key={entry.region} style={{ display: 'contents' }}>
                <dt>{entry.region}</dt>
                <dd>{entry.count} poti</dd>
              </div>
            ))}
          </dl>
        )}
        <ProcessingOutput job={job} report={null} />
      </div>
    </section>
  )
}

export default TrailScrapePanel
