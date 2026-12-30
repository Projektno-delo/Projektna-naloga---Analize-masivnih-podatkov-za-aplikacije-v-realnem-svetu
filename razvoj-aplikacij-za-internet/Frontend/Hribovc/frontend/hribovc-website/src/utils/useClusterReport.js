import { useCallback, useEffect, useState } from 'react'
import { apiUrl } from './api'

// Zadnje porocilo opravila na gruci (type: 'trails' ali 'sensors'), shranjeno v MongoDB.
export function useClusterReport(type, job) {
  const [report, setReport] = useState(null)

  const load = useCallback(() => {
    fetch(apiUrl(`/processing/report?type=${type}`))
      .then(response => response.ok ? response.json() : {})
      .then(data => setReport(data.report || null))
      .catch(() => {})
  }, [type])

  useEffect(load, [load])

  useEffect(() => {
    if (job?.status === 'done') load()
  }, [job?.status, load])

  return report
}
