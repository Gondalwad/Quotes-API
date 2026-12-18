import http from 'k6/http';
import { check } from 'k6';

export const options = {
    vus: 5,
    duration: '60s',
    summaryTrendStats: [
        'avg',
        'min',
        'med',
        'max',
        'p(50)',
        'p(95)',
        'p(99)'
    ]
};

export default function () {
    const response = http.get(
        'http://localhost:5000/api/debug/slow-quotes'
    );

    check(response, {
        'status is 200': (r) => r.status === 200
    });
}