import { useProcessingJob } from '../utils/useProcessingJob'
import { useClusterReport } from '../utils/useClusterReport'
import ProcessingOutput from './ProcessingOutput'
import './Processing.css'

const minutes = (seconds) => `${Math.round((seconds || 0) / 60)} min`

function SensorAnalysisPanel() {
  const { job, running, start } = useProcessingJob()
  const report = useClusterReport('sensors', job)
  const totals = report?.totals

  return (
    <section className="processing-panel">
      <div className="processing-block">
        <h2>Paketna analiza senzorjev</h2>
        <p className="processing-step">
          Meritve iz baze se berejo po paketih, vozlišča gruče jih analizirajo vzporedno.
        </p>
        <button type="button" className="auth-btn" disabled={running} onClick={() => start('/processing/sensors')}>
          {running ? 'Analiza teče...' : 'Zaženi analizo'}
        </button>
        {report && (
          <>
            <dl className="processing-summary">
              <dt>Zadnja analiza</dt>
              <dd>{new Date(report.createdAt).toLocaleString('sl-SI')}</dd>
              <dt>Naprave / meritve</dt>
              <dd>{totals.devices} / {totals.readings.toLocaleString('sl-SI')}</dd>
              <dt>Razdalja</dt>
              <dd>{Number(totals.distanceKm).toFixed(1)} km</dd>
              <dt>Mirovanje / hoja / intenzivno</dt>
              <dd>
                {minutes(totals.activitySeconds.still)} / {minutes(totals.activitySeconds.walk)} / {minutes(totals.activitySeconds.intense)}
              </dd>
              <dt>Sunki / možni padci</dt>
              <dd>{totals.shocks} / {totals.falls}</dd>
              <dt>Procesi / paketi</dt>
              <dd>{report.processes} / {report.batches}</dd>
              <dt>Branje iz baze / skupaj</dt>
              <dd>{Number(report.exportSeconds).toFixed(1)} s / {Number(report.totalSeconds).toFixed(1)} s</dd>
            </dl>
            <div className="processing-table-wrap">
              <table className="processing-table">
                <thead>
                  <tr>
                    <th>Naprava</th>
                    <th>Meritve</th>
                    <th>Razdalja</th>
                    <th>Povpr. hitrost</th>
                    <th>Hoja</th>
                    <th>Najdaljši postanek</th>
                    <th>Padci</th>
                  </tr>
                </thead>
                <tbody>
                  {report.devices.slice(0, 50).map(device => (
                    <tr key={device.deviceId}>
                      <td title={device.userEmail}>{device.deviceId}</td>
                      <td>{device.readings.toLocaleString('sl-SI')}</td>
                      <td>{Number(device.distanceKm).toFixed(2)} km</td>
                      <td>{Number(device.avgSpeedKmh).toFixed(1)} km/h</td>
                      <td>{minutes(device.activitySeconds.walk)}</td>
                      <td>{minutes(device.longestPauseSeconds)}</td>
                      <td>{device.falls}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
        <ProcessingOutput job={job} report={null} />
      </div>
    </section>
  )
}

export default SensorAnalysisPanel
