-- Run with SQL*Plus as an administrator. The password comes from test-passwords.local.sql, which is
-- not in git. Create it next to this file with one line: DEFINE testapp_password = "<your password>"
-- Without that file, SQL*Plus asks for the password.
SET VERIFY OFF
@@test-passwords.local.sql

-- Create test user/schema
CREATE USER testapp IDENTIFIED BY "&testapp_password"
    DEFAULT TABLESPACE USERS
    QUOTA UNLIMITED ON USERS;

GRANT CONNECT, RESOURCE, CREATE VIEW, CREATE SYNONYM, CREATE SEQUENCE, CREATE PROCEDURE, CREATE TRIGGER TO testapp;
GRANT SELECT ANY DICTIONARY TO testapp;

-- Connect as testapp
ALTER SESSION SET CURRENT_SCHEMA = testapp;

-- Tables
CREATE TABLE testapp.customers (
    id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    first_name VARCHAR2(100) NOT NULL,
    last_name VARCHAR2(100) NOT NULL,
    email VARCHAR2(200),
    country VARCHAR2(50),
    created_at TIMESTAMP DEFAULT SYSTIMESTAMP,
    is_active NUMBER(1) DEFAULT 1
);

CREATE TABLE testapp.categories (
    id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name VARCHAR2(100) NOT NULL,
    description VARCHAR2(500)
);

CREATE TABLE testapp.products (
    id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name VARCHAR2(200) NOT NULL,
    sku VARCHAR2(50) NOT NULL,
    price NUMBER(18,2) NOT NULL,
    category_id NUMBER REFERENCES testapp.categories(id),
    is_active NUMBER(1) DEFAULT 1,
    created_at TIMESTAMP DEFAULT SYSTIMESTAMP
);

CREATE TABLE testapp.orders (
    id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    customer_id NUMBER NOT NULL REFERENCES testapp.customers(id),
    order_date TIMESTAMP DEFAULT SYSTIMESTAMP,
    status VARCHAR2(20) DEFAULT 'pending',
    total_amount NUMBER(18,2)
);

CREATE TABLE testapp.order_items (
    id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    order_id NUMBER NOT NULL REFERENCES testapp.orders(id),
    product_id NUMBER NOT NULL REFERENCES testapp.products(id),
    quantity NUMBER(10) NOT NULL,
    unit_price NUMBER(18,2) NOT NULL
);

CREATE TABLE testapp.payments (
    id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    order_id NUMBER NOT NULL REFERENCES testapp.orders(id),
    amount NUMBER(18,2) NOT NULL,
    payment_method VARCHAR2(50),
    paid_at TIMESTAMP DEFAULT SYSTIMESTAMP
);

-- Indexes
CREATE INDEX testapp.idx_orders_customer ON testapp.orders(customer_id);
CREATE INDEX testapp.idx_orders_status ON testapp.orders(status);
CREATE INDEX testapp.idx_order_items_order ON testapp.order_items(order_id);
CREATE INDEX testapp.idx_products_category ON testapp.products(category_id);
CREATE UNIQUE INDEX testapp.idx_products_sku ON testapp.products(sku);

-- Sequences
CREATE SEQUENCE testapp.invoice_seq START WITH 1000 INCREMENT BY 1;

-- Synonyms
CREATE SYNONYM testapp.cust FOR testapp.customers;
CREATE SYNONYM testapp.prods FOR testapp.products;

-- Views
CREATE OR REPLACE VIEW testapp.vw_order_details AS
SELECT o.id AS order_id, o.order_date, o.status, o.total_amount,
       c.first_name, c.last_name, c.email
FROM testapp.orders o
JOIN testapp.customers c ON o.customer_id = c.id;

CREATE OR REPLACE VIEW testapp.vw_product_sales AS
SELECT p.name AS product_name, p.sku,
       SUM(oi.quantity) AS total_sold,
       SUM(oi.quantity * oi.unit_price) AS total_revenue
FROM testapp.products p
JOIN testapp.order_items oi ON p.id = oi.product_id
GROUP BY p.name, p.sku;

-- Procedures
CREATE OR REPLACE PROCEDURE testapp.create_order(
    p_customer_id IN NUMBER,
    p_total IN NUMBER,
    p_order_id OUT NUMBER
) AS
BEGIN
    INSERT INTO testapp.orders (customer_id, total_amount)
    VALUES (p_customer_id, p_total)
    RETURNING id INTO p_order_id;
END;
/

CREATE OR REPLACE PROCEDURE testapp.process_payment(
    p_order_id IN NUMBER,
    p_amount IN NUMBER,
    p_method IN VARCHAR2
) AS
BEGIN
    INSERT INTO testapp.payments (order_id, amount, payment_method)
    VALUES (p_order_id, p_amount, p_method);

    UPDATE testapp.orders SET status = 'paid' WHERE id = p_order_id;
END;
/

-- Functions
CREATE OR REPLACE FUNCTION testapp.get_customer_total(
    p_customer_id IN NUMBER
) RETURN NUMBER AS
    v_total NUMBER;
BEGIN
    SELECT NVL(SUM(total_amount), 0) INTO v_total
    FROM testapp.orders
    WHERE customer_id = p_customer_id AND status = 'paid';
    RETURN v_total;
END;
/

-- Trigger
CREATE OR REPLACE TRIGGER testapp.trg_order_total
    AFTER INSERT ON testapp.order_items
    FOR EACH ROW
BEGIN
    UPDATE testapp.orders
    SET total_amount = NVL(total_amount, 0) + (:NEW.quantity * :NEW.unit_price)
    WHERE id = :NEW.order_id;
END;
/

-- Insert test data
INSERT INTO testapp.categories (name, description) VALUES ('Electronics', 'Electronic devices and accessories');
INSERT INTO testapp.categories (name, description) VALUES ('Books', 'Physical and digital books');
INSERT INTO testapp.categories (name, description) VALUES ('Clothing', 'Apparel and fashion');

INSERT INTO testapp.customers (first_name, last_name, email, country) VALUES ('John', 'Smith', 'john@example.com', 'US');
INSERT INTO testapp.customers (first_name, last_name, email, country) VALUES ('Jane', 'Doe', 'jane@example.com', 'UK');
INSERT INTO testapp.customers (first_name, last_name, email, country) VALUES ('Bob', 'Wilson', 'bob@example.com', 'DE');
INSERT INTO testapp.customers (first_name, last_name, email, country) VALUES ('Alice', 'Brown', 'alice@example.com', 'FR');

INSERT INTO testapp.products (name, sku, price, category_id) VALUES ('Laptop Pro', 'LAP-001', 1299.99, 1);
INSERT INTO testapp.products (name, sku, price, category_id) VALUES ('Wireless Mouse', 'MOU-001', 29.99, 1);
INSERT INTO testapp.products (name, sku, price, category_id) VALUES ('SQL Mastery', 'BOK-001', 49.99, 2);
INSERT INTO testapp.products (name, sku, price, category_id) VALUES ('T-Shirt XL', 'CLO-001', 19.99, 3);
INSERT INTO testapp.products (name, sku, price, category_id) VALUES ('Headphones', 'HDP-001', 89.99, 1);

INSERT INTO testapp.orders (customer_id, status, total_amount) VALUES (1, 'paid', 1329.98);
INSERT INTO testapp.orders (customer_id, status, total_amount) VALUES (2, 'paid', 49.99);
INSERT INTO testapp.orders (customer_id, status, total_amount) VALUES (3, 'pending', 109.98);
INSERT INTO testapp.orders (customer_id, status, total_amount) VALUES (1, 'shipped', 19.99);

INSERT INTO testapp.order_items (order_id, product_id, quantity, unit_price) VALUES (1, 1, 1, 1299.99);
INSERT INTO testapp.order_items (order_id, product_id, quantity, unit_price) VALUES (1, 2, 1, 29.99);
INSERT INTO testapp.order_items (order_id, product_id, quantity, unit_price) VALUES (2, 3, 1, 49.99);
INSERT INTO testapp.order_items (order_id, product_id, quantity, unit_price) VALUES (3, 2, 1, 29.99);
INSERT INTO testapp.order_items (order_id, product_id, quantity, unit_price) VALUES (3, 5, 1, 89.99);
INSERT INTO testapp.order_items (order_id, product_id, quantity, unit_price) VALUES (4, 4, 1, 19.99);

INSERT INTO testapp.payments (order_id, amount, payment_method) VALUES (1, 1329.98, 'credit_card');
INSERT INTO testapp.payments (order_id, amount, payment_method) VALUES (2, 49.99, 'paypal');

COMMIT;
