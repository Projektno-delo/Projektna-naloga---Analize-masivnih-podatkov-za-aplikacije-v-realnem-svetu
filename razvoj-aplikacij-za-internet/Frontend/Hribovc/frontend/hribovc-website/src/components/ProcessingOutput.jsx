import './Processing.css'

const STEPS = {
  priprava: 'Priprava fotografij...',
  augmentacija: 'Porazdeljena augmentacija na gruči...',
  profil: 'Ustvarjanje profila obraza...',
  ucenje: 'Porazdeljeno iskanje parametrov modela...',
  zajem_poti: 'Porazdeljeno zajemanje poti s hribi.net...',
  analiza_senzorjev: 'Paketna analiza senzorskih meritev na gruči...',
}

const percent = (value) => `${(value * 100).toFixed(1)} %`

function ProcessingOutput({ job, report = job?.report }) {
  const busy = job && (job.status === 'queued' || job.status === 'running')
  const params = report?.best_params

  return (
    <div className="processing-block">
      {busy && <p className="processing-step">{STEPS[job.step] || 'Čakam na gručo...'}</p>}
      {job?.status === 'failed' && <p className="processing-error">{job.error}</p>}
      {report && (
        <dl className="processing-summary">
          <dt>Najboljši parametri</dt>
          <dd>C = {params.C}, gamma = {params.gamma}, {params.kernel}</dd>
          <dt>Točnost (križna validacija)</dt>
          <dd>{percent(report.cv_accuracy)}</dd>
          <dt>Točnost (testni podatki)</dt>
          <dd>{percent(report.test_accuracy)}</dd>
          <dt>Profili / vzorci</dt>
          <dd>{report.users.length} / {report.train_samples + report.test_samples}</dd>
          <dt>Procesi × niti</dt>
          <dd>{report.processes} × {report.threads_per_process}</dd>
          <dt>Čas iskanja</dt>
          <dd>{Number(report.search_seconds).toFixed(1)} s</dd>
        </dl>
      )}
      {job?.output && <pre className="processing-log">{job.output}</pre>}
    </div>
  )
}

export default ProcessingOutput
