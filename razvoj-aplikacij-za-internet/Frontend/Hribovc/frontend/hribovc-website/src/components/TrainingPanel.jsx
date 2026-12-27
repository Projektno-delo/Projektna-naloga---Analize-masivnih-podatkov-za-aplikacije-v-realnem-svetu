import { useEffect, useState } from 'react'
import { apiUrl } from '../utils/api'
import { useProcessingJob } from '../utils/useProcessingJob'
import ProcessingOutput from './ProcessingOutput'
import './Processing.css'

function TrainingPanel() {
  const [lastReport, setLastReport] = useState(null)
  const { job, running, start } = useProcessingJob()

  useEffect(() => {
    fetch(apiUrl('/processing/report'))
      .then(response => response.ok ? response.json() : {})
      .then(data => setLastReport(data.report || null))
      .catch(() => {})
  }, [])

  return (
    <section className="processing-panel">
      <div className="processing-block">
        <h2>Porazdeljeno učenje</h2>
        <p className="processing-step">Iskanje parametrov modela za prepoznavo obraza na gruči.</p>
        <button type="button" className="auth-btn" disabled={running} onClick={() => start('/processing/train')}>
          {running ? 'Program teče...' : 'Zaženi program'}
        </button>
        <ProcessingOutput job={job} report={job ? job.report : lastReport} />
      </div>
    </section>
  )
}

export default TrainingPanel
